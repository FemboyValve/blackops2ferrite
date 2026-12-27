using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;

namespace T6.Game;

// ============================================================================
// cg_entitiesArray for the killcam camera: an independent copy of the snapshot's entity states (previous and next, as
// CG_SetNextSnap keeps them) and the poses the cgame computes from them.
//   - players, corpses, items and missiles: the pose the presentation composes this frame (PresentationPose), or, on
//     a client without one (headless), the snapshot's evaluated pose (SnapshotPose);
//   - general entities and script movers: the interpolated trajectories (CG_InterpolateEntityPosition).
// ============================================================================
internal sealed class T6ClientKillcamEntities(Func<int> clientTime, Func<string, float> dvarFloat,
    Func<uint, T6WeaponDef> weaponDef, Func<Vector3, Vector3, Vector3, Vector3, int, uint, T6Trace> trace) : IT6KillcamEntities
{
    readonly Dictionary<int, T6MissilePresentation.Entity> motion = [];
    // centity_t.nextState.weapon as the entity array keeps it: the weapon of the last state received for an entity
    // number, also after the entity left the snapshot (the centity is not cleared; a new entity in the slot overwrites it).
    readonly Dictionary<int, uint> lastWeapon = [];
    ServerSnapshot? snapshot;

    /// <summary>The cgame's interpolation pair (cg.snap / cg.nextSnap / cg.frameInterpolation); without one (a fixture),
    /// the pair is the entity's own state times at cg.time.</summary>
    internal Func<T6CgameLerp>? FrameLerp { get; set; }

    /// <summary>CG_TransitionSnapshot: every entity's prevState takes its nextState.</summary>
    internal void Transition() { foreach (var entity in motion.Values) entity.Transition(); }

    /// <summary>The lerped pose of a player / corpse / item / missile (the presentation's), when a presentation exists.</summary>
    internal Func<int, (Vector3 Origin, Vector3 Angles)?>? PresentationPose { get; set; }
    /// <summary>The snapshot's evaluated pose of those entities.</summary>
    internal Func<int, (Vector3 Origin, Vector3 Angles)?>? SnapshotPose { get; set; }
    /// <summary>A tag's height above its entity's origin on the entity's DObj, when a presentation owns one.</summary>
    internal Func<int, string, float?>? TagHeightOwner { get; set; }
    /// <summary>XModel Z-extent (maxs.z - mins.z) for destructible killcam cameras.</summary>
    internal Func<int, float>? BoundsHeightOwner { get; set; }
    /// <summary>VehicleDef killcam camera parameters for vehicle / helicopter killcam cameras.</summary>
    internal Func<int, T6KillcamVehicleDef?>? VehicleDefOwner { get; set; }

    /// <summary>CG_SetNextSnap: every snapshot the cgame admits, before its transitions run.</summary>
    internal void Admit(ServerSnapshot next)
    {
        if (ReferenceEquals(next, snapshot)) return;
        var states = next.Extensions.TryGetValue(T6ServerGame.MovementEntityStateExtension, out byte[]? bytes)
            ? T6MovementEntitySnapshot.Decode(bytes) : [];
        if (snapshot is null || ((snapshot.SnapFlags ^ next.SnapFlags) & 4) != 0) motion.Clear();
        var seen = new HashSet<int>();
        foreach (var state in states)
        {
            seen.Add(state.Slot);
            lastWeapon[state.Slot] = BinaryPrimitives.ReadUInt32LittleEndian(state.Image.AsSpan(GL.entityState_s.weapon));
            var copy = new T6MissilePresentation.State(state.Slot, state.Generation, state.Image.ToArray(), false, -1, null);
            if (!motion.TryGetValue(state.Slot, out var entity) || entity.Current.Generation != state.Generation ||
                entity.Current.Type != copy.Type)
                motion[state.Slot] = new(copy, next.ServerTime);
            else
            {
                entity.Previous = entity.Current; entity.PreviousTime = entity.CurrentTime;
                entity.Current = copy; entity.CurrentTime = next.ServerTime;
            }
        }
        foreach (int slot in motion.Keys.Where(slot => !seen.Contains(slot)).ToArray()) motion.Remove(slot);
        snapshot = next;
    }

    internal void Reset() { motion.Clear(); lastWeapon.Clear(); snapshot = null; }

    /// <summary>cg_entitiesArray[entity].nextState.weapon whether or not the entity is in the snapshot (0 for a centity
    /// never used).</summary>
    internal uint RetainedWeapon(int entity) => lastWeapon.GetValueOrDefault(entity);

    public byte[]? NextState(int entity) => motion.TryGetValue(entity, out var state) ? state.Current.Image : null;

    public bool Pose(int entity, out Vector3 origin, out Vector3 angles) => Pose(entity, out origin, out angles, 0);

    bool Pose(int entity, out Vector3 origin, out Vector3 angles, int depth)
    {
        origin = angles = default;
        if (!motion.TryGetValue(entity, out var state)) return false;
        if (state.Current.Type is 0 or 6)
        {
            T6CgameLerp lerp;
            if (FrameLerp is { } frame) lerp = frame();
            else
            {
                float alpha = state.CurrentTime == state.PreviousTime ? 0.0f :
                    (float)(clientTime() - state.PreviousTime) / (state.CurrentTime - state.PreviousTime);
                lerp = new(state.PreviousTime, state.CurrentTime, alpha);
            }
            (origin, angles) = T6ClientEntityPose.Interpolate(state, lerp, dvarFloat);
            int parent = BinaryPrimitives.ReadUInt16LittleEndian(state.Current.Image.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
            if (parent >= 0 && parent != 0x3ff && depth < 8 && motion.ContainsKey(parent) &&
                Pose(parent, out Vector3 parentOrigin, out Vector3 parentAngles, depth + 1))
            {
                var parentFrame = T6ClientEntityPose.Frame(parentOrigin, parentAngles);
                (origin, angles) = T6ClientEntityPose.Link(state.Current.Pos.Delta, state.Current.Angles.Delta, parentFrame);
            }
            return true;
        }
        if ((PresentationPose?.Invoke(entity) ?? SnapshotPose?.Invoke(entity)) is not { } pose) return false;
        (origin, angles) = pose;
        return true;
    }

    public bool TagHeight(int entity, string tag, out float height)
    {
        height = 0.0f;
        if (TagHeightOwner?.Invoke(entity, tag) is not { } value) return false;
        height = value;
        return true;
    }

    public float BoundsHeight(int entity) => BoundsHeightOwner?.Invoke(entity) ?? 0.0f;

    public T6KillcamVehicleDef? VehicleDef(int entity) => VehicleDefOwner?.Invoke(entity);

    public T6Trace Trace(Vector3 start, Vector3 mins, Vector3 maxs, Vector3 end, int passEntity, uint mask) =>
        trace(start, mins, maxs, end, passEntity, mask);

    public T6WeaponDef WeaponDef(uint weapon) => weaponDef(weapon);
    public float DvarFloat(string name) => dvarFloat(name);
}
