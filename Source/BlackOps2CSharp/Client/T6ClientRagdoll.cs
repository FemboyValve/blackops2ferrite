using T6.Content;
using System.Numerics;
using Ferrite.Managed;

namespace T6.Game;

// ============================================================================
// The client ragdolls: retail's ragdoll body pool and state machine (ragdoll.cpp, ragdoll_update.cpp, source_part111/112),
// simulated by the engine's skeletal physics (SkeletalPhysics: the model's physics asset, which T6RagdollPhysicsBuilder
// builds from ragdoll.cfg definition 1).
//
//   Ragdoll_CreateRagdollForDObj 0074ed40   Request: refused while 16 ragdolls simulate (Ragdoll_CountPhysicsBodies > 15)
//                                           and when the 32-body pool is full ("Ragdoll allocation failed, out of ragdoll
//                                           bodies (obj %d)"); the caller asks again (CG_CalcEntityRagdollPositions makes
//                                           the ragdoll lazily every frame its trajectory is a ragdoll one).
//   BS_DOBJ_WAIT                            the component keeps its last two poses (RetainPoseHistory); the physics starts
//                                           on the next update with each body's velocity from them (retail
//                                           Ragdoll_EstimateInitialVelocities from its two captured orientation buffers).
//   BS_RUNNING / Ragdoll_CheckIdle 00755460 idle when the bodies' mean Z is below -2500 (thresh 00b46ff0), when the body
//                                           ran longer than ragdoll_max_life, or when more than 0.75 of its bodies
//                                           (ACTOR_DEFAULT_BADPLACE_AWARENESS) are asleep or below Z -10000 for more than
//                                           250 ms (stableTime > 0xfa).
//   BS_IDLE                                 the simulation stops and the last simulated pose stays on the bones
//                                           (Stop(keepOverrides)); a launch or an explosion wakes it (Ragdoll_BodyNewState
//                                           BS_RUNNING): the physics starts again from that pose.
//   Ragdoll_Launch 00753e40 /               up to two stored launches: force * ragdoll_bullet_force / the body count, or
//   Ragdoll_LaunchUpdate 00753f00           / 1 with a hit location (only to the bodies whose p1 is the location's bone),
//                                           applied for one step at the body position plus a random offset in [-1, 1)
//                                           per axis.
//   Ragdoll_ExplosionEvent 007532??         the 4 nearest running or idle ragdolls whose root is within
//                                           ragdoll_reactivation_cutoff of the predicted player and not culled from the
//                                           view (R_CullPoint, -100): per body inside the outer radius a force along the
//                                           given direction (or away from the origin; z = 0 for a cylinder) plus
//                                           ragdoll_explode_upbias in z, normalized, * ragdoll_explode_force * the falloff
//                                           scale / the body count; the falloff is 1 inside the inner radius, else
//                                           (outer^2 - d^2) / (outer^2 - inner^2).
// Units: forces scale by 1 / delta_min like the masses (T6RagdollDefinition.cs header). The random offsets use the CRT
// rand() LCG (holdrand * 0x343fd + 0x269ec3, >> 17); retail shares that state with every other rand() caller, so the
// sequence here is the same generator on its own state.
// ============================================================================
internal sealed class T6ClientRagdolls
{
    internal const int PoolSize = 32;              // g_ragdoll_body_pool
    internal const int MaxSimulating = 16;         // Ragdoll_CreateRagdollForDObj: 0xf < Ragdoll_CountPhysicsBodies refuses
    const int StableMsec = 0xfa;
    const float StableFraction = 0.75f;            // ACTOR_DEFAULT_BADPLACE_AWARENESS 00abcc50
    const float FallenMeanZ = -2500f;              // thresh 00b46ff0
    const float FallenZ = -10000f;                 // __real_c61c4000
    const int MaxStoredLaunches = 2;
    const int MaxExplosionBodies = 4;
    const float ExplosionCullCutoff = -100f;       // __real_c2c80000

    enum State { DObjWait, Running, Idle }

    sealed class Body(int entity, int generation, CSkeletalMeshComponent component)
    {
        internal readonly int Entity = entity, Generation = generation;
        internal readonly CSkeletalMeshComponent Component = component;
        internal State State = State.DObjWait;
        internal int StateMsec, StableTime;
        internal readonly List<(Vector3 Force, string? HitBone)> StoredLaunches = [];
        internal SkeletalPhysicsBodyState[] Bodies = [];
    }

    readonly Dictionary<int, Body> bodies_ = [];
    // The entity incarnations whose model has no ragdoll (no physics asset: no definition-1 skeleton): not asked again.
    readonly Dictionary<int, int> refused_ = [];
    readonly Func<string, float> dvarFloat_;
    readonly Func<string, int> dvarInt_;
    readonly Action<string> log_;
    readonly HashSet<string> reported_ = [];
    uint holdrand_ = 1;   // the CRT's initial seed
    // ragdoll_debug, or NOT RETAIL the process trace T6_RAGDOLL_TRACE=1 (a run without cheats cannot set the cheat dvar).
    static readonly bool TraceVariable = Environment.GetEnvironmentVariable("T6_RAGDOLL_TRACE") == "1";
    bool Tracing => TraceVariable || dvarInt_("ragdoll_debug") != 0;

    internal T6ClientRagdolls(Func<string, float> dvarFloat, Func<string, int> dvarInt, Action<string> log)
    {
        dvarFloat_ = dvarFloat; dvarInt_ = dvarInt; log_ = log;
    }

    internal int Count => bodies_.Count;
    internal int SimulatingCount => bodies_.Values.Count(b => b.State != State.Idle);

    /// <summary>Whether the ragdoll drives this entity's pose: its presentation must not publish an animated pose.</summary>
    internal bool Drives(int entity, int generation) => bodies_.TryGetValue(entity, out var body) && body.Generation == generation;

    /// <summary>
    /// CG_CreateRagdollObject / the lazy creation of CG_CalcEntityRagdollPositions: false while the ragdoll cannot be made
    /// now (ragdoll_enable off, 16 simulating, the pool full), and the caller asks again on a later frame.
    /// </summary>
    internal bool Request(int entity, int generation, CSkeletalMeshComponent component)
    {
        if (bodies_.TryGetValue(entity, out var held))
        {
            if (held.Generation == generation && ReferenceEquals(held.Component, component)) return true;
            Release(entity);
        }
        if (refused_.TryGetValue(entity, out int refusedGeneration) && refusedGeneration == generation) return false;
        if (dvarInt_("ragdoll_enable") == 0) return false;
        if (SimulatingCount > MaxSimulating - 1) return false;
        if (bodies_.Count >= PoolSize)
        {
            Report($"pool:{entity}", $"Ragdoll allocation failed, out of ragdoll bodies (obj {entity})");
            return false;
        }
        component.Physics.RetainPoseHistory(true);
        bodies_.Add(entity, new Body(entity, generation, component));
        if (Tracing) log_($"Ragdoll: entity {entity} requested ({component.SkeletalMesh.Identity})");
        return true;
    }

    /// <summary>The entity's ragdoll ends (its entity reset or freed, Ragdoll_Remove): the pose goes back to its owner.</summary>
    internal void Release(int entity)
    {
        if (!bodies_.Remove(entity, out var body)) return;
        if (body.Component.Physics.IsSimulating) body.Component.Physics.Stop(keepOverrides: false);
        body.Component.Physics.RetainPoseHistory(false);
    }

    /// <summary>Ragdoll_Launch: stores the force for the next update (at most two).</summary>
    internal void Launch(int entity, Vector3 force, string? hitBone)
    {
        if (!bodies_.TryGetValue(entity, out var body) || body.StoredLaunches.Count >= MaxStoredLaunches) return;
        body.StoredLaunches.Add((force, hitBone));
    }

    /// <summary>Ragdoll_ExplosionEvent for the primary local client.</summary>
    internal void Explosion(bool cylinder, Vector3 origin, float innerRadius, float outerRadius, Vector3 direction, float scale,
        Vector3 viewerOrigin, Func<Vector3, float, bool> cullPoint)
    {
        if (outerRadius == 0f) return;
        float outerSq = outerRadius * outerRadius, innerSq = innerRadius * innerRadius;
        float falloff = innerSq < outerSq ? 1f / (outerSq - innerSq) : 0f;
        float cutoff = dvarFloat_("ragdoll_reactivation_cutoff");
        cutoff *= cutoff;
        var nearest = bodies_.Values.Where(b => b.State != State.DObjWait && b.Component.Physics.IsSimulating || b.State == State.Idle)
            .Select(b => (Body: b, Root: RootOrigin(b))).Where(x => x.Root is not null)
            .OrderBy(x => Vector3.DistanceSquared(x.Root!.Value, origin)).Take(MaxExplosionBodies).ToArray();
        foreach (var (body, rootOrNull) in nearest)
        {
            Vector3 root = rootOrNull!.Value;
            if (Vector3.DistanceSquared(root, viewerOrigin) > cutoff || cullPoint(root, ExplosionCullCutoff)) continue;
            Vector3 toRoot = root - origin;
            if (cylinder) toRoot.Z = 0f;
            if (toRoot.LengthSquared() >= outerSq) continue;
            if (body.State == State.Idle && !Wake(body)) continue;
            body.StateMsec = 0;
            int count = ReadBodies(body);
            if (count == 0) continue;
            var forces = new List<SkeletalPhysicsForce>(count);
            float perBody = 1f / count;
            for (int i = 0; i < count; ++i)
            {
                Vector3 point = body.Bodies[i].BodyToWorld.Translation + RandomOffset();
                Vector3 d = point - origin;
                float distSq = d.LengthSquared();
                if (distSq >= outerSq) continue;
                float strength = distSq > innerSq ? (outerSq - distSq) * falloff * scale : scale;
                Vector3 push = direction;
                if (push == Vector3.Zero)
                {
                    push = d;
                    if (cylinder) push.Z = 0f;
                    push = Normalize(push);
                }
                push.Z += dvarFloat_("ragdoll_explode_upbias");
                push = Normalize(push);
                Vector3 force = push * (dvarFloat_("ragdoll_explode_force") * strength * perBody) / T6RagdollConfig.DeltaMin;
                forces.Add(new(i, force, point));
            }
            if (forces.Count != 0) body.Component.Physics.ApplyForces(forces.ToArray());
        }
    }

    /// <summary>One client frame of every ragdoll (Ragdoll_Update over the pool): the start, the launches, the idle test.</summary>
    internal void Update(int msec)
    {
        foreach (var body in bodies_.Values.ToArray())
        {
            switch (body.State)
            {
                case State.DObjWait:
                    if (!StartPhysics(body, seedVelocity: true)) break;
                    if (Tracing)
                        log_($"Ragdoll: entity {body.Entity} started ({body.Component.Physics.BodyCount} bodies, {SimulatingCount} simulating)");
                    body.State = State.Running;
                    body.StateMsec = 0;
                    body.StableTime = 0;
                    goto case State.Running;
                case State.Running:
                    ApplyLaunches(body);
                    body.StateMsec += msec;
                    if (CheckIdle(body, msec))
                    {
                        // BS_IDLE: the simulation ends; the last simulated pose stays on the bones.
                        body.Component.Physics.Stop(keepOverrides: true);
                        body.State = State.Idle;
                        if (Tracing)
                            log_($"Ragdoll: entity {body.Entity} idle after {body.StateMsec} ms");
                    }
                    break;
                case State.Idle:
                    if (body.StoredLaunches.Count != 0 && Wake(body)) ApplyLaunches(body);
                    break;
            }
        }
    }

    // Ragdoll_BodyNewState(BS_RUNNING) from BS_IDLE: the physics starts again from the held pose, at rest.
    bool Wake(Body body)
    {
        if (!StartPhysics(body, seedVelocity: false)) return false;
        body.State = State.Running;
        body.StateMsec = 0;
        body.StableTime = 0;
        return true;
    }

    bool StartPhysics(Body body, bool seedVelocity)
    {
        var options = new SkeletalPhysicsStartOptions(SkeletalPhysicsMotion.Dynamic, SeedVelocityFromPose: seedVelocity,
            Layer: WorldBodyLayer.Ragdoll, ApplyPoseOverrides: true);
        if (body.Component.Physics.TryStart(options, out var status)) return true;
        switch (status)
        {
            case SkeletalPhysicsStartStatus.ModelNotLoaded:
                return false;   // the DObj is not ready yet (BS_DOBJ_WAIT holds)
            case SkeletalPhysicsStartStatus.AlreadyActive:
                return true;
            default:
                // The model has no ragdoll (a model without definition 1's bones, Ragdoll_CreatePhysObj), or the engine
                // refused the body set: the ragdoll is released and the entity keeps its own pose.
                Report($"start:{body.Component.SkeletalMesh.Identity}:{status}",
                    $"Ragdoll: no ragdoll for entity {body.Entity} ({body.Component.SkeletalMesh.Identity}): {status}");
                Release(body.Entity);
                refused_[body.Entity] = body.Generation;
                return false;
        }
    }

    void ApplyLaunches(Body body)
    {
        if (body.StoredLaunches.Count == 0) return;
        int count = ReadBodies(body);
        var forces = new List<SkeletalPhysicsForce>();
        float bulletForce = dvarFloat_("ragdoll_bullet_force");
        foreach (var (force, hitBone) in body.StoredLaunches)
        {
            // Ragdoll_Launch: / the body count, or / 1 for a hit location.
            Vector3 perBody = force * (bulletForce / (hitBone is null ? Math.Max(count, 1) : 1)) / T6RagdollConfig.DeltaMin;
            for (int i = 0; i < count; ++i)
            {
                if (hitBone is not null && !string.Equals(ChildBoneName(body, i), hitBone, StringComparison.OrdinalIgnoreCase))
                    continue;
                forces.Add(new(i, perBody, body.Bodies[i].BodyToWorld.Translation + RandomOffset()));
            }
        }
        body.StoredLaunches.Clear();
        if (forces.Count != 0) body.Component.Physics.ApplyForces(forces.ToArray());
    }

    // Ragdoll_LaunchUpdate matches the hit location's bone against each BoneDef's animBoneNames[1] (p1).
    static string? ChildBoneName(Body body, int bodyIndex)
    {
        var def = T6RagdollDefinitions.Client;
        string bone = body.Bodies[bodyIndex].BoneName;
        return def?.Bones.FirstOrDefault(b => string.Equals(b.P0, bone, StringComparison.OrdinalIgnoreCase))?.P1;
    }

    bool CheckIdle(Body body, int msec)
    {
        int count = ReadBodies(body);
        if (count == 0) return true;
        float meanZ = 0f;
        for (int i = 0; i < count; ++i) meanZ += body.Bodies[i].BodyToWorld.Translation.Z;
        if (meanZ / count < FallenMeanZ) return true;
        if (body.StateMsec > dvarInt_("ragdoll_max_life")) return true;
        int stable = 0;
        for (int i = 0; i < count; ++i)
            if (body.Bodies[i].Asleep || body.Bodies[i].BodyToWorld.Translation.Z <= FallenZ) ++stable;
        if (count * StableFraction < stable) body.StableTime += msec;
        else body.StableTime = 0;
        return body.StableTime > StableMsec;
    }

    int ReadBodies(Body body)
    {
        var physics = body.Component.Physics;
        if (!physics.IsSimulating) return 0;
        int count = physics.BodyCount;
        if (body.Bodies.Length < count) body.Bodies = new SkeletalPhysicsBodyState[count];
        return physics.ReadBodies(body.Bodies.AsSpan(0, count));
    }

    Vector3? RootOrigin(Body body)
    {
        if (body.State == State.Idle)
        {
            var world = body.Component.GetWorldTransform();
            return world.Translation;
        }
        int count = ReadBodies(body);
        for (int i = 0; i < count; ++i) if (body.Bodies[i].Root) return body.Bodies[i].BodyToWorld.Translation;
        return null;
    }

    // rand() per component, scaled as (rand * 2 * 2^-15 - 1): [-1, 1).
    Vector3 RandomOffset()
    {
        float Next()
        {
            holdrand_ = unchecked(holdrand_ * 0x343fd + 0x269ec3);
            return (holdrand_ >> 17 & 0x7fff) * 2f * 3.0517578125e-05f - 1f;
        }
        float x = Next(), y = Next(), z = Next();
        return new(x, y, z);
    }

    static Vector3 Normalize(Vector3 v) => v.LengthSquared() > 0f ? Vector3.Normalize(v) : v;

    void Report(string key, string message)
    {
        if (reported_.Add(key)) log_(message);
    }
}

/// <summary>The parsed ragdoll.cfg of the mounted zones (definition 1 is the client's).</summary>
internal static class T6RagdollDefinitions
{
    static T6RagdollDef? client_;
    internal static T6RagdollDef? Client => client_;
    internal static void Set(T6RagdollDef? def) => client_ = def;

    /// <summary>Ragdoll_Register: `exec ragdoll.cfg` from the mounted zones; null without the rawfile.</summary>
    internal static T6RagdollDef? LoadClient(T6.Content.Loader.XAssetDatabase database, Action<string> log)
    {
        var entry = database.Find(T6.Content.Loader.XAssetType.RawFile, "ragdoll.cfg");
        if (entry == null || database.IsDefault(T6.Content.Loader.XAssetType.RawFile, "ragdoll.cfg")) return null;
        var memory = database.Memory;
        string text = System.Text.Encoding.Latin1.GetString(memory.Span(memory.U32(entry.Header + T6.Content.Loader.L.RawFile.buffer),
            memory.I32(entry.Header + T6.Content.Loader.L.RawFile.len)));
        var messages = new List<string>();
        var defs = T6RagdollConfig.Parse(text, messages);
        foreach (string message in messages) log(message);
        return defs[T6RagdollConfig.ClientDef].InUse ? defs[T6RagdollConfig.ClientDef] : null;
    }
}
