using System.Buffers.Binary;
using System.Numerics;
using Ferrite.Managed;
using T6.Content.Gsc;
using L = T6.Content.Loader.L;

namespace T6.Game;

// ============================================================================
// The cgame vehicle owner (cg_vehicle.cpp / cg_vehicles_mp.cpp): per-centity
// cgVehicle_t state store, VehicleDef lookup from entityState_s, and CG_Vehicle
// state updates (wheels, rotors, throttle, stunned, heli damage state, wheel
// surface / sliding / colliding / peeling out, and height-lock containment).
// ============================================================================

/// <summary>Per-centity client vehicle state (cgVehicle_t + client NitrousVehicle query fields).</summary>
internal sealed class T6ClientVehicleState
{
    public const int WheelCount = 6;

    /// <summary>front_left=0, front_right=1, back_left=2, back_right=3, middle_left=4, middle_right=5.</summary>
    public readonly int[] WheelSurfType = new int[WheelCount];

    /// <summary>m_wheel_state[i].m_state == WHEEL_STATE_SKIDDING (CScrCmd_IsWheelSliding).</summary>
    public readonly bool[] WheelSliding = new bool[WheelCount];

    /// <summary>(m_wheels[i]->m_wheel_flags &amp; 1) != 0 (CScrCmd_IsWheelColliding).</summary>
    public readonly bool[] WheelColliding = new bool[WheelCount];

    public int FireTime;
    public int Flags;
    public float MaterialTime;
    public float MaterialTime2;

    public float SteerYaw;
    public float BodyRoll;
    public short GunPitch;
    public short GunYaw;
    public float TargetRotorSpeed;
    public float RotorSpeed;
    public int HeliDamageState;

    /// <summary>True when cent->nitrousVeh is active (VehicleDef.isNitrous != 0 &amp;&amp; nextState.un3 != 0).</summary>
    public bool HasNitrous;

    /// <summary>NitrousVehicle::m_flags (bit 0x1000 = stunned, written by CScrCmd_SetStunned).</summary>
    public int NitrousFlags;

    public bool Stunned
    {
        get => (NitrousFlags & T6ClientVehicle.NitrousFlagStunned) != 0;
        set
        {
            if (value) NitrousFlags |= T6ClientVehicle.NitrousFlagStunned;
            else NitrousFlags &= ~T6ClientVehicle.NitrousFlagStunned;
        }
    }

    /// <summary>NitrousVehicle::m_throttle (or unpacked lerp.u.vehicle throttle when non-Nitrous).</summary>
    public float Throttle;

    /// <summary>NitrousVehicle::m_forward_vel (or forward-axis dot trDelta when non-Nitrous).</summary>
    public float ForwardVelocity;

    public int DefIndex = -1;
    public int Generation = -1;
}

/// <summary>Per-world owner of active client vehicle states, keyed by centity number.</summary>
internal sealed class T6ClientVehicleStore
{
    readonly Dictionary<int, T6ClientVehicleState> states = [];

    public int Count => states.Count;

    public bool TryGet(int entNum, out T6ClientVehicleState state) => states.TryGetValue(entNum, out state!);

    public T6ClientVehicleState? Find(int entNum) => states.TryGetValue(entNum, out var state) ? state : null;

    public T6ClientVehicleState GetOrCreate(int entNum, int generation = -1)
    {
        if (states.TryGetValue(entNum, out var existing))
        {
            if (generation >= 0 && existing.Generation >= 0 && existing.Generation != generation)
            {
                var fresh = new T6ClientVehicleState { Generation = generation };
                states[entNum] = fresh;
                return fresh;
            }
            return existing;
        }
        var created = new T6ClientVehicleState { Generation = generation };
        states[entNum] = created;
        return created;
    }

    public T6ClientVehicleState? Update(IT6ClientGame game, int entNum, ReadOnlySpan<byte> nextState,
        int generation, Vector3 entityAngles, int frametimeMs)
    {
        if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(nextState)))
        {
            states.Remove(entNum);
            return null;
        }
        var state = GetOrCreate(entNum, generation);
        T6ClientVehicle.UpdateState(game, state, nextState, entityAngles, frametimeMs);
        return state;
    }

    public bool Remove(int entNum) => states.Remove(entNum);

    public void Prune(IReadOnlySet<int> activeEntities)
    {
        if (states.Count == 0) return;
        List<int>? stale = null;
        foreach (int key in states.Keys)
        {
            if (!activeEntities.Contains(key))
                (stale ??= []).Add(key);
        }
        if (stale == null) return;
        foreach (int key in stale)
            states.Remove(key);
    }

    public void Clear() => states.Clear();
}

internal static class T6ClientVehicle
{
    public const int EntityTypeHelicopter = 0xc;
    public const int EntityTypePlane = 0xd;
    public const int EntityTypeVehicle = 0xe;
    public const int EntityTypeVehicleCorpse = 0xf;

    /// <summary>NitrousVehicle::m_flags bit 0x1000 set/cleared by CScrCmd_SetStunned (t6mp 0x006c6860).</summary>
    public const int NitrousFlagStunned = 0x1000;

    /// <summary>Retail peel-out throttle threshold (0x3f666666 = 0.9f, CScrCmd_IsVehiclePeelingOut).</summary>
    public static readonly float PeelOutThrottleThreshold = BitConverter.UInt32BitsToSingle(0x3f666666);

    /// <summary>Retail throttle unpack factor (0x38000100 = 1.0f / 32767.0f, CScrCmd_GetThrottle).</summary>
    public static readonly float ThrottleUnpackScale = BitConverter.UInt32BitsToSingle(0x38000100);

    const int LerpU = GL.entityState_s.lerp + GL.LerpEntityState.u;
    const int TrDeltaOffset = GL.entityState_s.lerp + GL.LerpEntityState.pos + GL.trajectory_t.trDelta;
    const int ThrottleOffset = LerpU + GL.LerpEntityStateVehicle.field3_0x18;
    const int SteerYawOffset = LerpU + GL.LerpEntityStateVehicle.steerYaw;
    const int BodyRollOffset = LerpU + GL.LerpEntityStateVehicle.bodyRoll;
    const int GunPitchOffset = LerpU + GL.LerpEntityStateVehicle.gunPitch;
    const int GunYawOffset = LerpU + GL.LerpEntityStateVehicle.gunYaw;
    const int TargetRotorSpeedOffset = LerpU + GL.LerpEntityStateVehicle.targetRotorSpeed;

    // Retail CG_Vehicle_PreControllers tank tread scroll constant (___real_3bba2e8c = 1 / 176.0f, delta_min = 0.001f).
    static readonly float TankTexScrollFactor = BitConverter.UInt32BitsToSingle(0x3bba2e8c);

    public static int GetEntityType(ReadOnlySpan<byte> state) =>
        BinaryPrimitives.ReadInt16LittleEndian(state[GL.entityState_s.eType..]);

    public static bool IsVehicleEntityType(int eType) =>
        eType is EntityTypeHelicopter or EntityTypePlane or EntityTypeVehicle or EntityTypeVehicleCorpse;

    public static bool IsWheeledVehicleEntityType(int eType) =>
        eType is EntityTypeVehicle or EntityTypeVehicleCorpse;

    public static bool IsHelicopterEntityType(int eType) => eType == EntityTypeHelicopter;

    /// <summary>VehicleDef table index at nextState.un2 byte 2 (cent +0x26e).</summary>
    public static int GetDefIndex(ReadOnlySpan<byte> state) => state[GL.entityState_s.un2 + 2];

    public static bool TryGetVehicleDef(IT6ClientGame game, ReadOnlySpan<byte> state, out uint def)
    {
        int defIndex = GetDefIndex(state);
        if ((uint)defIndex >= (uint)game.VehicleDefs.Count)
        {
            def = 0;
            return false;
        }
        def = game.VehicleDefs.Def(defIndex);
        return def != 0;
    }

    public static uint RequireVehicleDef(IT6ClientGame game, ReadOnlySpan<byte> state, uint routine, string name)
    {
        int defIndex = GetDefIndex(state);
        if ((uint)defIndex >= (uint)game.VehicleDefs.Count)
            throw new GscTrapException(routine,
                $"{name}: vehicle def index {defIndex} is outside the registered table ({game.VehicleDefs.Count})");
        return game.VehicleDefs.Def(defIndex);
    }

    public static bool IsNitrousDef(IT6ClientGame game, uint def) =>
        game.Database.Memory.I32(def + (uint)L.VehicleDef.isNitrous) != 0;

    /// <summary>
    /// CG_GetPlayerVehicleWeapon (t6zm 007e1d50 / g_weapon.cpp 0062d500): resolves the vehicle weapon a player in a
    /// vehicle seat uses from the viewlocked vehicle centity's entityState_s and VehicleDef, returning 0 when no
    /// vehicle weapon is present.
    /// </summary>
    public static uint GetPlayerVehicleWeapon(IT6ClientGame game, T6PlayerState ps, int viewlockedEntNum,
        Func<int, byte[]?> entityState)
    {
        if (!T6BgWeaponsPs.UsingVehicleWeapon(game.LiveWeaponDvars.Values, ps))
            return 0u;
        if (viewlockedEntNum is < 0 or >= T6GameMemory.MAX_GENTITIES or 0x3ff)
            return 0u;
        if (entityState(viewlockedEntNum) is not { } state)
            return 0u;
        if (!IsVehicleEntityType(GetEntityType(state)))
            return 0u;
        if (!TryGetVehicleDef(game, state, out uint vdef))
            return 0u;
        var z = game.Database.Memory;
        uint gunner = (uint)(ps.VehiclePos - 1);
        if (gunner < 4)
            return (uint)(z.U16(vdef + (uint)L.VehicleDef.gunnerWeaponIndex + gunner * 2) & 0xff);
        if (ps.VehiclePos == 0)
        {
            uint w = BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(GL.entityState_s.weapon));
            if ((w & 0xff) == 0)
            {
                int driverGun = z.I32(vdef + (uint)L.VehicleDef.driverControlledGunPos);
                if (driverGun >= 0 && driverGun < 4)
                    return (uint)(z.U16(vdef + (uint)L.VehicleDef.gunnerWeaponIndex + (uint)driverGun * 2) & 0xff);
            }
            return w;
        }
        return 0u;
    }

    /// <summary>nextState.un1 byte (CScr_GetHeliDamageState, t6mp 0x007cbbb0).</summary>
    public static int ReadHeliDamageState(ReadOnlySpan<byte> state) => state[GL.entityState_s.un1];

    /// <summary>Unpacked lerp.u.vehicle throttle short * (1 / 32767) (CScrCmd_GetThrottle, t6mp 0x007c08f0).</summary>
    public static float ReadUnpackedThrottle(ReadOnlySpan<byte> state) =>
        (float)BinaryPrimitives.ReadInt16LittleEndian(state[ThrottleOffset..]) * ThrottleUnpackScale;

    /// <summary>Unpacked targetRotorSpeed byte [0..255] normalized to [0..1].</summary>
    public static float ReadTargetRotorSpeed(ReadOnlySpan<byte> state) =>
        state[TargetRotorSpeedOffset] * (1.0f / 255.0f);

    /// <summary>VehicleDef::maxSpeed (CScrCmd_GetMaxSpeed, t6mp 0x007c0af0).</summary>
    public static float ReadMaxSpeed(IT6ClientGame game, uint def) =>
        game.Database.Memory.F32(def + (uint)L.VehicleDef.maxSpeed);

    /// <summary>VehicleDef::nitrousVehParams.m_reverse_scale * VehicleDef::maxSpeed (CScrCmd_GetMaxReverseSpeed, t6mp 0x007c0cb0).</summary>
    public static float ReadMaxReverseSpeed(IT6ClientGame game, uint def)
    {
        var z = game.Database.Memory;
        float reverseScale = z.F32(def + (uint)(L.VehicleDef.nitrousVehParams + L.VehicleParameter.m_reverse_scale));
        float maxSpeed = z.F32(def + (uint)L.VehicleDef.maxSpeed);
        return reverseScale * maxSpeed;
    }

    /// <summary>VehicleDef::nitrousVehParams.m_peel_out_max_speed (CScrCmd_IsVehiclePeelingOut, t6mp 0x004258f0).</summary>
    public static float ReadPeelOutMaxSpeed(IT6ClientGame game, uint def) =>
        game.Database.Memory.F32(def + (uint)(L.VehicleDef.nitrousVehParams + L.VehicleParameter.m_peel_out_max_speed));

    /// <summary>Maps a client wheel surface type index to its retail string name (CScrCmd_GetWheelSurface, t6mp 0x0068f830).</summary>
    public static string SurfaceTypeName(int surfType)
    {
        if (surfType == 0) return "none";
        if ((uint)(surfType - 1) < 0x1fu && surfType < T6BulletTables.SurfaceTypeNames.Length)
            return T6BulletTables.SurfaceTypeNames[surfType];
        return "default";
    }

    /// <summary>CScrCmd_IsVehiclePeelingOut predicate: Nitrous active, throttle &gt; 0.9f, forwardVel &lt; m_peel_out_max_speed.</summary>
    public static bool IsPeelingOut(IT6ClientGame game, T6ClientVehicleState? state, uint def)
    {
        if (state == null || !state.HasNitrous) return false;
        if (!(PeelOutThrottleThreshold < state.Throttle)) return false;
        float maxSpeed = ReadPeelOutMaxSpeed(game, def);
        return state.ForwardVelocity < maxSpeed;
    }

    /// <summary>One cosmetic client wheel ground probe ray (world-space start to end).</summary>
    public readonly record struct WheelGroundProbe(Vector3 Start, Vector3 End);

    /// <summary>
    /// Populates up to <see cref="T6ClientVehicleState.WheelCount"/> wheel ground probes along
    /// <paramref name="downDirection"/> without heap allocation.
    /// </summary>
    public static int BuildWheelGroundProbes(ReadOnlySpan<Vector3> wheelOrigins, Vector3 downDirection,
        float probeDistance, Span<WheelGroundProbe> destination)
    {
        if (wheelOrigins.IsEmpty || destination.IsEmpty || !float.IsFinite(probeDistance) || probeDistance <= 0f)
            return 0;
        float lenSq = downDirection.LengthSquared();
        if (!float.IsFinite(lenSq) || lenSq < 1e-12f)
            return 0;
        Vector3 delta = (downDirection / MathF.Sqrt(lenSq)) * probeDistance;
        int count = Math.Min(Math.Min(wheelOrigins.Length, destination.Length), T6ClientVehicleState.WheelCount);
        for (int i = 0; i < count; ++i)
        {
            Vector3 start = wheelOrigins[i];
            destination[i] = new WheelGroundProbe(start, start + delta);
        }
        return count;
    }

    /// <summary>
    /// Traces 1..6 cosmetic client vehicle wheel ground probes in a single native <see cref="World.TraceBatch"/>
    /// crossing without heap allocation, updating <see cref="T6ClientVehicleState.WheelColliding"/> and
    /// <see cref="T6ClientVehicleState.WheelSurfType"/>. Does not touch server vehicle simulation.
    /// </summary>
    public static int ProbeWheelGroundBatch(World? world, T6ClientVehicleState state,
        ReadOnlySpan<WheelGroundProbe> probes, Span<HitResultCore> outHits = default,
        CollisionChannel channel = CollisionChannel.Vehicle, ulong ignoredGameObject = 0)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (world is null || probes.IsEmpty) return 0;
        int count = Math.Min(probes.Length, T6ClientVehicleState.WheelCount);
        Span<TraceQuery> queries = stackalloc TraceQuery[T6ClientVehicleState.WheelCount];
        Span<HitResultCore> localHits = stackalloc HitResultCore[T6ClientVehicleState.WheelCount];
        Span<TraceResult> results = stackalloc TraceResult[T6ClientVehicleState.WheelCount];
        for (int i = 0; i < count; ++i)
        {
            queries[i] = TraceQuery.Raycast(probes[i].Start, probes[i].End, channel) with
            {
                IgnoreOwner = true,
                IgnoredGameObject = ignoredGameObject,
            };
        }
        try
        {
            world.TraceBatch(queries[..count], localHits[..count], results[..count]);
        }
        catch (InvalidOperationException) { return 0; }
        catch (NotSupportedException) { return 0; }
        return ApplyWheelGroundBatchResults(state, results[..count], localHits[..count], outHits);
    }

    /// <summary>
    /// Applies batched wheel trace results to <paramref name="state"/> without heap allocation.
    /// </summary>
    public static int ApplyWheelGroundBatchResults(T6ClientVehicleState state,
        ReadOnlySpan<TraceResult> results, ReadOnlySpan<HitResultCore> hits, Span<HitResultCore> outHits = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        int count = Math.Min(Math.Min(results.Length, hits.Length), T6ClientVehicleState.WheelCount);
        int collidingCount = 0;
        for (int i = 0; i < count; ++i)
        {
            bool hit = results[i].Succeeded && results[i].HasHits && hits[i].BlockingHit;
            state.WheelColliding[i] = hit;
            if (hit)
            {
                int surfType = hits[i].SurfaceType;
                if (surfType == 0 && hits[i].SurfaceFlags != 0)
                    surfType = (int)((hits[i].SurfaceFlags >> 20) & 0x3fu);
                state.WheelSurfType[i] = surfType;
                ++collidingCount;
            }
            else
            {
                state.WheelSurfType[i] = 0;
            }
            if (i < outHits.Length)
                outHits[i] = hits[i];
        }
        return collidingCount;
    }

    /// <summary>
    /// Updates per-centity cgVehicle_t state from nextState (CG_Vehicle_PreControllers, cg_vehicle.cpp).
    /// </summary>
    public static void UpdateState(IT6ClientGame game, T6ClientVehicleState state, ReadOnlySpan<byte> nextState,
        Vector3 entityAngles, int frametimeMs)
    {
        state.DefIndex = GetDefIndex(nextState);
        state.SteerYaw = BinaryPrimitives.ReadSingleLittleEndian(nextState[SteerYawOffset..]);
        state.BodyRoll = BinaryPrimitives.ReadSingleLittleEndian(nextState[BodyRollOffset..]);
        state.GunPitch = BinaryPrimitives.ReadInt16LittleEndian(nextState[GunPitchOffset..]);
        state.GunYaw = BinaryPrimitives.ReadInt16LittleEndian(nextState[GunYawOffset..]);
        state.TargetRotorSpeed = ReadTargetRotorSpeed(nextState);
        state.HeliDamageState = ReadHeliDamageState(nextState);

        if (frametimeMs > 0)
        {
            float dt = frametimeMs * 0.001f;
            float delta = state.TargetRotorSpeed - state.RotorSpeed;
            float step = Math.Clamp(delta, -dt, dt);
            state.RotorSpeed = Math.Clamp(state.RotorSpeed + step, 0.0f, 1.0f);
        }
        else
        {
            state.RotorSpeed = state.TargetRotorSpeed;
        }

        bool hasDef = TryGetVehicleDef(game, nextState, out uint def);
        bool nitrousDef = hasDef && IsNitrousDef(game, def);
        int modelIndex = BinaryPrimitives.ReadInt32LittleEndian(nextState[GL.entityState_s.un3..]);
        if (nitrousDef && modelIndex != 0)
            state.HasNitrous = true;
        else if (!nitrousDef)
            state.HasNitrous = false;

        if (!state.HasNitrous)
            state.Throttle = ReadUnpackedThrottle(nextState);

        // Forward velocity from pose forward axis dot nextState.lerp.pos.trDelta (cg_vehicle.cpp 678..686).
        if (!state.HasNitrous || ((uint)state.NitrousFlags >> 0x11 & 1) != 0)
        {
            Span<float> angles = stackalloc float[3] { entityAngles.X, entityAngles.Y, entityAngles.Z };
            Span<float> axis = stackalloc float[9];
            GscBuiltinsCommon.AnglesToAxis(angles, axis);
            float vx = BinaryPrimitives.ReadSingleLittleEndian(nextState[TrDeltaOffset..]);
            float vy = BinaryPrimitives.ReadSingleLittleEndian(nextState[(TrDeltaOffset + 4)..]);
            float vz = BinaryPrimitives.ReadSingleLittleEndian(nextState[(TrDeltaOffset + 8)..]);
            state.ForwardVelocity = axis[0] * vx + axis[1] * vy + axis[2] * vz;
        }

        // Tank tread texture scroll (cg_vehicle.cpp 687..696).
        if (hasDef && game.Database.Memory.I16(def + (uint)L.VehicleDef.type) == 2)
        {
            float scroll = state.ForwardVelocity * TankTexScrollFactor * (float)frametimeMs
                * game.Database.Memory.F32(def + (uint)L.VehicleDef.texScrollScale) * 0.001f;
            state.MaterialTime += scroll;
            state.MaterialTime2 += scroll;
        }
        else
        {
            state.MaterialTime = 0.0f;
            state.MaterialTime2 = 0.0f;
        }
    }

    // ===== t6mp 007c9ac0 (body 0048b290): CScr_IsInsideHeightLock =====
    // Checks cent->pose.origin XY against every enabled heli_height_lock patch's
    // world bounds (patch.origin + cm.cmodels[patch.model].mins/maxs).
    public static bool IsInsideHeightLock(IT6ClientGame game, Vector3 origin)
    {
        if (game.ServerImage is not { } image) return false;                                   // a remote client has no server memory
        int count = image.HeliHeightPatchCount;
        if (count <= 0) return false;
        var mem = image.Memory;
        var z = game.Database.Memory;
        uint clipMap = game.LevelClipMapHeader();
        int numSubModels = z.I32(clipMap + (uint)L.clipMap_t.numSubModels);
        uint cmodels = z.U32(clipMap + (uint)L.clipMap_t.cmodels);
        for (int i = 0; i < count; ++i)
        {
            uint patch = T6ServerGame.HeliHeightPatchesAddress + (uint)(i * T6ServerGame.HeliHeightPatchSize);
            if (mem.I32(patch + 0x14) == 0) continue;
            int model = mem.I32(patch);
            if ((uint)model >= (uint)numSubModels) continue;
            uint cmodel = cmodels + (uint)(model * L.cmodel_t.Size);
            float ox = mem.F32(patch + 4);
            float oy = mem.F32(patch + 8);
            float minX = ox + z.F32(cmodel + (uint)L.cmodel_t.mins);
            float maxX = ox + z.F32(cmodel + (uint)L.cmodel_t.maxs);
            if (origin.X < minX || origin.X > maxX) continue;
            float minY = oy + z.F32(cmodel + (uint)L.cmodel_t.mins + 4);
            float maxY = oy + z.F32(cmodel + (uint)L.cmodel_t.maxs + 4);
            if (origin.Y >= minY && origin.Y <= maxY)
                return true;
        }
        return false;
    }
}

internal sealed partial class T6ClientScriptWorld
{
    readonly T6ClientVehicleStore vehicles = new();

    /// <summary>Per-centity cgVehicle_t state store for this cgame world.</summary>
    internal T6ClientVehicleStore Vehicles => vehicles;

    internal void ClearVehicles() => vehicles.Clear();

    /// <summary>Updates client vehicle state for every active vehicle centity in the current snapshot.</summary>
    internal void UpdateClientVehicles(int frametimeMs)
    {
        RequireGameplayPhase();
        if (snapshot == null)
        {
            vehicles.Clear();
            return;
        }
        var active = new HashSet<int>();
        foreach (var pair in entities)
        {
            int number = pair.Key;
            var entity = pair.Value;
            if (!T6ClientVehicle.IsVehicleEntityType(T6ClientVehicle.GetEntityType(entity.Image)))
                continue;
            active.Add(number);
            vehicles.Update(game, number, entity.Image, entity.Generation, CentPose(number).Angles, frametimeMs);
        }
        vehicles.Prune(active);
    }
}
