using System.Numerics;
using T6.Content.Loader;
using static T6.Game.T6FxScheduling;

namespace T6.Game;

// ============================================================================
// Client-created dynamic entities (DynEntCl_CreateEntityModel and what a thrown model needs), over the owners the port already has:
//
//   T6ClientDynEntModels      the 256 extra model slots, the spawned limit and its cleanup, the fade list (DynEntCl_AddEntityModel 0053dbf0,
//                             DynEntCl_CleanUpOldModels, DynEntCl_SetFadeOut 00540540, DynEntCl_DestroyEntityModel 0053d8e0)
//   T6ClientDebrisBodies      the physics body (WorldRigidBody from the model's collision geometry, DynEntCl_CreatePhysObj 0053f340) and its skeletal draw
//   T6ClientDynEntForces      the custom force of DynEntCl_CreateEntityModel's Phys_ObjAddCustomForce (applied in T6ClientDebrisBodies.Spawn)
//
// This file is the adapter between the first two (the resources the pool's contract asks for) and DynEntCl_CreateEntityModel's own sequence.
// Recomp: Game/Client/src/Misc/DynEntity_client.cpp:783-860 (0053f430); client image addresses of the pool: Docs/T6ClientDynEntLifetimePort.md.
// ============================================================================

/// <summary>The pool's resources over a debris body: one physics body and one draw per dynent slot.</summary>
internal sealed class T6ClientDynEntDebrisResources(T6ClientDebrisBodies debris, XMemory memory) : IT6ClientDynEntModelResources
{
    internal sealed class Handle(int debrisId)
    {
        internal readonly int DebrisId = debrisId;
        internal bool Physics = true;
    }

    /// <summary>The preset a model without a PhysPreset has its geometry captured with; the body gets the spawn's own (Phys_CalcPreset) preset.</summary>
    static readonly T6DestructiblePhysicsCapture.Preset GeometryPreset = new("", 0, 1f, 0.25f, 1f, 1f, 1f, 0f, 0f, 0, 1f,
        Vector3.Zero, Vector3.Zero, Vector3.Zero);

    bool HasPhysPreset(uint model) => memory.U32(model + (uint)L.XModel.physPreset) != 0;

    public void Prepare(uint model) => debris.Prepare(model, HasPhysPreset(model) ? null : GeometryPreset);

    // 0053f430: dynEntDef->physPreset = the model's own, else param_7.
    public object Create(ushort absoluteId, uint model, int ownerEntity, int ownerGeneration, int begin,
        Matrix4x4 transform, T6ClientDebrisBodies.Hit hit, T6DestructiblePhysicsCapture.Preset? presetOverride)
    {
        if (!HasPhysPreset(model) && presetOverride is null)
            throw new InvalidOperationException("A dynent model without a PhysPreset needs the caller's preset.");
        return new Handle(debris.Spawn(model, ownerEntity, ownerGeneration, begin, transform, hit, null,
            HasPhysPreset(model) ? null : presetOverride));
    }

    public Frame CompletedPose(object resource)
    {
        var handle = (Handle)resource;
        if (!debris.TryPose(handle.DebrisId, out Matrix4x4 transform))
            throw new InvalidOperationException("The dynent's body is already retired.");
        return new Frame(transform.Translation, Quaternion.CreateFromRotationMatrix(transform));
    }

    public bool HasPhysics(object resource) => ((Handle)resource).Physics;

    public void RecreatePhysics(object resource) =>
        throw new NotSupportedException("Recreating a burnt dynent's physics (DynEntCl_SetBurning) is not ported with the client dynent bodies.");

    public void DestroyPhysics(object resource) => ((Handle)resource).Physics = false;

    public void Unlink(object resource) => debris.Retire(((Handle)resource).DebrisId);

    // The renderer's burn amount (GfxEntity.destructibleBurnAmount) has no consumer on a debris draw.
    public void PublishBurn(object resource, float amount) { }
}

/// <summary>DynEntCl_CreateEntityModel and the per-frame update / removal of the dynents it makes.</summary>
internal sealed class T6ClientDynEntOwner : IDisposable
{
    /// <summary>The 0xffff DynEntCl_CreateEntityModel answers when it made none.</summary>
    internal const ushort Failed = 0xffff;

    readonly T6ClientDynEntModels pool;
    readonly XMemory memory;
    readonly Func<int> time;
    readonly Action<string>? log;
    readonly HashSet<uint> unsupported = [];

    internal T6ClientDynEntOwner(T6ClientDebrisBodies debris, XMemory memory, ushort originalCount, T6FxRuntime effects,
        uint burnDefinition, Func<int> time, Func<int> spawnedLimit, Func<Vector3> viewOrigin, Action<string>? log = null)
    {
        this.memory = memory ?? throw new ArgumentNullException(nameof(memory));
        this.time = time ?? throw new ArgumentNullException(nameof(time));
        this.log = log;
        ArgumentNullException.ThrowIfNull(viewOrigin);
        pool = new T6ClientDynEntModels(originalCount, new T6ClientDynEntDebrisResources(debris, memory), effects, burnDefinition,
            time, spawnedLimit, () => false, () => new[] { viewOrigin() });
    }

    internal int Count => pool.Count;

    /// <summary>
    /// DynEntCl_CreateEntityModel 0053f430 (DynEntity_client.cpp:783-860): a clutter dynent of <paramref name="model"/> at <paramref name="transform"/>
    /// (position and axis; retail: origin and quaternion), a body from the model's collision geometry, then Phys_ObjAddCustomForce(body,
    /// <paramref name="hitPoint"/>, <paramref name="force"/>, <paramref name="mod"/>, preset). <paramref name="defaultPreset"/> is the caller's
    /// physPreset argument (param_7), used only by a model that has none. The slot comes from DynEntCl_AddEntityModel (the spawned limit and its cleanup);
    /// the result is the absolute dynent id, <see cref="Failed"/> when none was made.
    /// </summary>
    internal ushort CreateEntityModel(uint model, Matrix4x4 transform, Vector3 hitPoint, Vector3 force, int mod,
        Func<T6DestructiblePhysicsCapture.Preset>? defaultPreset = null)
    {
        if (model == 0 || unsupported.Contains(model)) return Failed;
        T6DestructiblePhysicsCapture.Preset? fallback = null;
        if (memory.U32(model + (uint)L.XModel.physPreset) == 0)
        {
            if (defaultPreset is null)
            {
                unsupported.Add(model);
                log?.Invoke($"T6ClientDynEntOwner: model 0x{model:x8} has no PhysPreset and the caller gave none");
                return Failed;
            }
            fallback = defaultPreset();
        }
        try { pool.Prepare(model); }
        catch (Exception failure) when (failure is InvalidDataException or InvalidOperationException or NotSupportedException
            or ArgumentException or KeyNotFoundException or OverflowException)
        {
            unsupported.Add(model);
            log?.Invoke($"T6ClientDynEntOwner: skipping dynent model 0x{model:x8} ({failure.Message})");
            return Failed;
        }
        try { return pool.Spawn(model, -1, 0, time(), transform, new T6ClientDebrisBodies.Hit(hitPoint, force, mod), fallback); }
        catch (Exception failure) when (failure is InvalidDataException or InvalidOperationException or NotSupportedException
            or ArgumentException or KeyNotFoundException or OverflowException)
        {
            log?.Invoke($"T6ClientDynEntOwner: dynent model 0x{model:x8} was not created ({failure.Message})");
            return Failed;
        }
    }

    /// <summary>DynEntCl_SetFadeOut 00540540: the dynent fades out after 25 s and is destroyed one second later.</summary>
    internal void SetFadeOut(ushort id) => pool.SetFadeOut(id);

    /// <summary>The debris body of a live dynent (what the FX bolt of T6ClientDebrisBodies.CaptureFxBolt names).</summary>
    internal bool TryDebrisId(ushort id, out int debrisId)
    {
        debrisId = 0;
        try
        {
            if (pool.Require(id).Resource is not T6ClientDynEntDebrisResources.Handle handle) return false;
            debrisId = handle.DebrisId;
            return true;
        }
        catch (InvalidOperationException) { return false; }
    }

    /// <summary>The per-frame update: the fade list, the burn list and the poses (T6ClientDynEntModels.Frame). Run before the debris bodies' own frame.</summary>
    internal void Frame() => pool.Frame();

    /// <summary>DynEntCl_Shutdown: every extra dynent is destroyed.</summary>
    public void Dispose() => pool.Dispose();
}

/// <summary>What the retail player lane hands the dynent owner when CG_DropWeaponClip throws a clip.</summary>
internal readonly record struct T6RetailClipDrop(uint ClipModel, uint BodyModel, Matrix4x4 Transform, Vector3 HitPoint, Vector3 Force);

/// <summary>The arithmetic of CG_DropWeaponClip 00469ee0 and CG_GetPlayerVelocity 00469c80.</summary>
internal static class T6ClientDropWeaponClip
{
    /// <summary>CG_DropWeaponClip 00469ee0: a note younger than this (cg.time - 100 &lt; dropWeaponClipTime) still throws the clip.</summary>
    internal const int WindowMilliseconds = 100;

    // DCONSTr_portalMinClipArea (client 00ab65cc): ApplyKnockBack's pm_flags 1 scale, 0.02f (GFinishPlayerDamage.cs ApplyKnockBack: c00ae0).
    const float VelocityScale = 0.02f;
    // DCONSTcg_hudSplitscreenCompassScale (00ad3b7c): 1.0f, as the tag axis test's target and the up axis scale.
    const float One = 1f;
    // delta_min (008d1850 note in source_part109.cpp:2260): 0.001f.
    const float AxisTolerance = 0.001f;
    // playerMaxs.z: the player hull's top (bg_pmove playerMaxs 15, 15, 70).
    const float PlayerMaxsZ = 70f;

    /// <summary>
    /// CG_GetPlayerVelocity 00469c80 (source_part21.cpp:2353-2455): the entity's displacement between the two snapshots as units per second, taken as a
    /// direction and clamped to g_speed (a zero displacement stays zero). No time between the snapshots: zero.
    /// </summary>
    internal static Vector3 PlayerVelocity(Vector3 previous, Vector3 next, int snapServerTime, int nextSnapServerTime, int gSpeed)
    {
        int delta = nextSnapServerTime - snapServerTime;
        if (delta == 0) return Vector3.Zero;
        float seconds = delta;
        if (delta < 0) seconds += 4294967296f;                  // the unsigned conversion (___real_4f800000)
        float scale = 1000f / seconds;                          // DCONSTsnd_isbig_distance
        float velocityY = (next.Y - previous.Y) * scale;
        float velocityX = (next.X - previous.X) * scale;
        float velocityZ = (next.Z - previous.Z) * scale;
        float speed = MathF.Sqrt(velocityY * velocityY + velocityX * velocityX + velocityZ * velocityZ);
        float divisor = 0f <= -speed ? 1f : speed;
        float inverse = 1f / divisor;
        velocityX *= inverse; velocityY *= inverse; velocityZ *= inverse;
        if ((float)gSpeed < speed) speed = gSpeed;
        return new Vector3(velocityX * speed, velocityY * speed, velocityZ * speed);
    }

    /// <summary>
    /// CG_DropWeaponClip 00469ee0 (source_part21.cpp:1337-1377) after the clip model and the tag matrix are known: the tag's first axis must be a unit
    /// vector (|len^2 - 1| &lt;= 0.001); the body is at the tag origin with the tag axis, the force point is the tag origin lowered by playerMaxs.z, and the
    /// force is the player's velocity * 0.02 less the tag's third axis.
    /// </summary>
    internal static bool TryBuild(Vector3 axis0, Vector3 axis1, Vector3 axis2, Vector3 tagOrigin, Vector3 playerVelocity,
        out Matrix4x4 transform, out Vector3 hitPoint, out Vector3 force)
    {
        transform = default; hitPoint = default; force = default;
        float deviation = MathF.Abs((axis0.Y * axis0.Y + axis0.X * axis0.X + axis0.Z * axis0.Z) - One);
        if (!(deviation <= AxisTolerance)) return false;
        transform = new Matrix4x4(axis0.X, axis0.Y, axis0.Z, 0, axis1.X, axis1.Y, axis1.Z, 0, axis2.X, axis2.Y, axis2.Z, 0,
            tagOrigin.X, tagOrigin.Y, tagOrigin.Z, 1);
        hitPoint = new Vector3(tagOrigin.X, tagOrigin.Y, tagOrigin.Z - PlayerMaxsZ);
        force = new Vector3(playerVelocity.X * VelocityScale - axis2.X * One, playerVelocity.Y * VelocityScale - axis2.Y * One,
            playerVelocity.Z * VelocityScale - axis2.Z * One);
        return true;
    }

    /// <summary>
    /// The defaultPreset of CG_DropWeaponClip (source_part21.cpp:1347-1363) for a clip model with no PhysPreset: a zeroed preset, DObjPhysicsGetBounds of
    /// the DObj the call was given (XModelGetBounds of its first model: the player body) as the dimensions, the clip model's first collision surface
    /// type (collSurfs->surfFlags, 0xd00000 without collSurfs; arithmetic shift 20, 6 bits) into Phys_CalcPreset 006e6990 (t6zm 00415e90).
    /// </summary>
    internal static T6DestructiblePhysicsCapture.Preset DefaultPreset(XMemory memory, uint clipModel, uint bodyModel)
    {
        Span<float> dimensions = stackalloc float[3];
        for (uint axis = 0; axis < 3; ++axis)
            dimensions[(int)axis] = memory.F32(bodyModel + (uint)L.XModel.maxs + axis * 4) - memory.F32(bodyModel + (uint)L.XModel.mins + axis * 4);
        uint collSurfs = memory.U32(clipModel + (uint)L.XModel.collSurfs);
        int surfaceFlags = collSurfs == 0 ? 0xd00000 : memory.I32(collSurfs + (uint)L.XModelCollSurf_s.surfFlags);
        PhysPreset preset = default;
        T6PhysPreset.Phys_CalcPreset(ref preset, dimensions, (surfaceFlags >> 20) & 0x3f);
        return new T6DestructiblePhysicsCapture.Preset("defaultPreset", (uint)preset.Flags, preset.Mass, preset.Bounce, preset.Friction,
            preset.BulletForceScale, preset.ExplosiveForceScale, preset.PiecesSpreadFraction, preset.PiecesUpwardVelocity, preset.CanFloat,
            preset.GravityScale, preset.CenterOfMassOffset, preset.BuoyancyBoxMin, preset.BuoyancyBoxMax);
    }
}
