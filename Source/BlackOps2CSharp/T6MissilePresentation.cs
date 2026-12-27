using System.Buffers.Binary;
using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

// Client-owned immutable entity images. Rendering never reads live server memory.
// CG_CalcEntityLerpPositions / CG_Missile / IsWeaponRetrieveable are the policy authority.
internal sealed partial class T6MissilePresentation
{
    internal readonly record struct Trajectory(byte Type, int Time, int Duration, Vector3 Base, Vector3 Delta);
    internal sealed class State(int slot, int generation, byte[] image, bool parentValid, int parentGeneration, T6DObjAnimMat? parentTag)
    {
        internal readonly int Slot = slot, Generation = generation;
        internal readonly byte[] Image = image;
        internal readonly bool ParentValid = parentValid;
        internal readonly int ParentGeneration = parentGeneration;
        internal readonly T6DObjAnimMat? ParentTag = parentTag;
        internal int ParentSlot => BinaryPrimitives.ReadUInt16LittleEndian(Image.AsSpan(GL.entityState_s.clientLinkInfo)) - 1;
        internal int Type => BinaryPrimitives.ReadInt16LittleEndian(Image.AsSpan(GL.entityState_s.eType));
        internal uint U32(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(Image.AsSpan(offset, 4));
        internal int I32(int offset) => unchecked((int)U32(offset));
        internal uint Flags => U32(GL.entityState_s.lerp + GL.LerpEntityState.eFlags);
        internal uint Flags2 => U32(GL.entityState_s.lerp + GL.LerpEntityState.eFlags2);
        internal uint Weapon => U32(GL.entityState_s.weapon);
        internal int LaunchTime => I32(GL.entityState_s.lerp + GL.LerpEntityState.u);
        internal Trajectory Pos => ReadTrajectory(Image, GL.entityState_s.lerp + GL.LerpEntityState.pos);
        internal Trajectory Angles => ReadTrajectory(Image, GL.entityState_s.lerp + GL.LerpEntityState.apos);
    }
    internal sealed class Entity(State state, int time)
    {
        internal State Previous = state, Current = state;
        internal int PreviousTime = time, CurrentTime = time, MiscTime;
        internal bool IgnitionPlayed;
        internal bool TrailStarted;
        internal int TrailEffectId;
        /// <summary>CG_TransitionSnapshot: prevState = nextState.lerp.</summary>
        internal void Transition() { Previous = Current; PreviousTime = CurrentTime; }
    }
    readonly Dictionary<int, Entity> entities = [];
    int snapshotTime = int.MinValue;
    internal IReadOnlyDictionary<int, Entity> Entities => entities;

    /// <summary>CG_TransitionSnapshot: every missile's prevState takes its nextState.</summary>
    internal void Transition() { foreach (var entity in entities.Values) entity.Transition(); }

    /// <summary>CG_SetNextSnap: the snapshot that became cg.nextSnap (each one once, in order). The entity states shift
    /// (prevState = the old nextState); the pose reads them against the cgame pair (<see cref="T6CgameLerp"/>).</summary>
    internal void Snapshot(ServerSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.ServerTime == snapshotTime) return;
        if (!snapshot.Extensions.TryGetValue(T6ServerGame.MissileStateExtension, out byte[]? bytes))
        { entities.Clear(); snapshotTime = snapshot.ServerTime; return; }
        // Validate the entire packet before publishing any state.
        State[] states = Decode(bytes);
        var seen = new HashSet<int>();
        foreach (var state in states)
        {
            seen.Add(state.Slot);
            if (!entities.TryGetValue(state.Slot, out var entity) || entity.Current.Generation != state.Generation ||
                entity.Current.ParentSlot != state.ParentSlot || entity.Current.ParentGeneration != state.ParentGeneration)
                entities[state.Slot] = new(state, snapshot.ServerTime);
            else
            {
                entity.Previous = entity.Current; entity.PreviousTime = entity.CurrentTime;
                entity.Current = state; entity.CurrentTime = snapshot.ServerTime;
            }
        }
        foreach (int slot in entities.Keys.Where(slot => !seen.Contains(slot)).ToArray()) entities.Remove(slot);
        snapshotTime = snapshot.ServerTime;
    }

    internal static State[] Decode(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false));
        if (reader.ReadInt32() != 2) throw new InvalidDataException("Unknown missile entity snapshot version.");
        int count = reader.ReadInt32();
        if (count is < 0 or > T6GameMemory.MAX_GENTITIES) throw new InvalidDataException("Invalid missile entity count.");
        var result = new State[count]; var seen = new HashSet<int>();
        for (int i = 0; i < count; ++i)
        {
            int slot = reader.ReadInt32(), generation = reader.ReadInt32(), size = reader.ReadInt32();
            if (slot is < 0 or >= T6GameMemory.MAX_GENTITIES || !seen.Add(slot) || size != GL.entityState_s.Size)
                throw new InvalidDataException("Invalid missile entity identity or image size.");
            byte[] image = reader.ReadBytes(size);
            if (image.Length != size) throw new EndOfStreamException("Truncated missile entity image.");
            if (BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(GL.entityState_s.number)) != slot ||
                BinaryPrimitives.ReadInt16LittleEndian(image.AsSpan(GL.entityState_s.eType)) is < 0 or > 20)
                throw new InvalidDataException("Missile entity image identity/type mismatch.");
            byte valid = reader.ReadByte();
            if (valid > 1) throw new InvalidDataException("Invalid missile link-valid flag.");
            int parentGeneration = reader.ReadInt32();
            byte tagged = reader.ReadByte();
            if (tagged > 1) throw new InvalidDataException("Invalid missile parent-tag flag.");
            T6DObjAnimMat? tag = tagged == 0 ? null : new T6DObjAnimMat(new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()), reader.ReadSingle());
            result[i] = new(slot, generation, image, valid != 0, parentGeneration, tag);
        }
        if (reader.BaseStream.Position != reader.BaseStream.Length) throw new InvalidDataException("Trailing missile snapshot bytes.");
        var bySlot = result.ToDictionary(state => state.Slot);
        foreach (var state in result)
        {
            if (state.ParentValid && (!bySlot.TryGetValue(state.ParentSlot, out var parent) || parent.Generation != state.ParentGeneration))
                throw new InvalidDataException("Missing or recycled linked entity ancestor.");
            bool tagged = state.ParentValid && (state.Image[GL.entityState_s.clientLinkInfo + 3] & 2) == 0;
            if (tagged != state.ParentTag.HasValue || (!state.ParentValid && state.ParentGeneration != -1))
                throw new InvalidDataException("Linked entity tag metadata disagrees with source state.");
            var chain = new HashSet<int>();
            var link = state;
            while (link.ParentValid)
            {
                if (!chain.Add(link.Slot)) throw new InvalidDataException("Cyclic linked entity ancestry.");
                link = bySlot[link.ParentSlot];
            }
        }
        return result;
    }

    static Trajectory ReadTrajectory(byte[] image, int offset)
    {
        var tr = image.AsSpan(offset, GL.trajectory_t.Size);
        int Int(int o) => BinaryPrimitives.ReadInt32LittleEndian(image.AsSpan(offset + o));
        float Float(int o) => BitConverter.Int32BitsToSingle(Int(o));
        return new(tr[0], Int(4), Int(8), new(Float(12), Float(16), Float(20)), new(Float(24), Float(28), Float(32)));
    }

    internal static bool Visible(State state, int time, bool demoPlaying = false) =>
        (state.Flags & 0x20) == 0 && (!demoPlaying || (state.Flags2 & 0x20000) == 0) && time >= state.LaunchTime;

    // CG_Missile's retrievable rest timestamp uses previous trajectory velocity, not finite differences.
    internal static void UpdateRetrievable(Entity entity, T6WeaponDef def, int time)
    {
        if (!def.bRetrievable) return;
        if (entity.MiscTime == 0)
        {
            Vector3 v = entity.Previous.Pos.Delta;
            float length = v.X * v.X + v.Y * v.Y + v.Z * v.Z;
            if ((double)length <= 0.000001 || entity.Current.ParentValid)
            { entity.MiscTime = time; return; } // source jumps directly to sound/model policy
        }
        if (entity.MiscTime < entity.Current.LaunchTime) entity.MiscTime = 0;
    }
    internal static bool Retrieveable(Entity entity, T6WeaponDef def, IT6WeaponDefs defs, T6PlayerState ps,
        int time, int hintTime, int stuckHintTime, bool hasWorldModel2)
    {
        uint weapon = ResolveWeapon(entity.Current, defs);
        if (!def.bRetrievable || !hasWorldModel2 || !T6BgWeaponsPs.PlayerHasWeapon(ps, weapon)) return false;
        int ammo = T6BgWeaponsAmmo.WeaponAmmo(defs, ps, weapon);
        if (ammo > ((ps.EFlags2 & 0x100) != 0 ? 1 : 0) || entity.MiscTime == 0) return false;
        return time - entity.MiscTime > (entity.Current.ParentValid ? stuckHintTime : hintTime);
    }
    internal static uint ResolveWeapon(State state, IT6WeaponDefs defs) =>
        (state.Weapon & 0xff) >= defs.LastParsedWeaponIndex + 1 ? 0 : state.Weapon;

    internal static Vector3 Evaluate(Trajectory tr, int atTime, Func<string, float> gravity)
    {
        if (tr.Type is 0 or 1 or 10 or 14) return tr.Base; // caller-side stationary guards
        float t = unchecked(atTime - tr.Time) * .001f;
        Vector3 Linear(float seconds) => new(tr.Delta.X * seconds + tr.Base.X,
            tr.Delta.Y * seconds + tr.Base.Y, tr.Delta.Z * seconds + tr.Base.Z);
        switch (tr.Type)
        {
            case 3 or 11 or 12: return Linear(t);
            case 4:
                int end = unchecked(tr.Time + tr.Duration);
                t = unchecked(Math.Min(atTime, end) - tr.Time) * .001f;
                return Linear(0 > t ? 0 : t);
            case 5:
                // Paired ZM00639c25: zero-period sine retains the trajectory base.
                if (tr.Duration == 0) return tr.Base;
                float cycle = unchecked(atTime - tr.Time) / (float)tr.Duration;
                float phase = cycle * BitConverter.Int32BitsToSingle(0x40490fdb); // actual0047f84f
                phase *= 2f;
                return Linear(MathF.Sin(phase));
            case 6 or 7 or 13 or 15:
                Vector3 value = Linear(t);
                double drop = (double)gravity(tr.Type is 6 or 13 ? "bg_gravity" : tr.Type == 7 ? "bg_lowGravity" : "bg_moonGravity") * .5;
                drop *= t; drop *= t;
                value.Z = (float)((double)value.Z - drop);
                return value;
            case 8 or 9:
                end = unchecked(tr.Time + tr.Duration);
                t = unchecked(Math.Min(atTime, end) - tr.Time) * .001f;
                if (tr.Duration == 0) return tr.Base;
                double length = Math.Sqrt(((double)tr.Delta.Y * tr.Delta.Y + (double)tr.Delta.X * tr.Delta.X) + (double)tr.Delta.Z * tr.Delta.Z);
                float speed = (float)(length / ((double)tr.Duration * .001f));
                float flen = MathF.Sqrt(tr.Delta.X * tr.Delta.X + tr.Delta.Y * tr.Delta.Y + tr.Delta.Z * tr.Delta.Z);
                if (!(-flen < 0)) flen = 1;
                float inv = 1 / flen;
                Vector3 n = new(tr.Delta.X * inv, tr.Delta.Y * inv, tr.Delta.Z * inv);
                float k = speed * (tr.Type == 8 ? .5f : -.5f) * t * t;
                Vector3 b = tr.Type == 8 ? tr.Base : Linear(t);
                return new(n.X * k + b.X, n.Y * k + b.Y, n.Z * k + b.Z);
            default: throw new T6WeaponTrap(0x0047f7a0, $"missile trajectory type {tr.Type} is unsupported");
        }
    }
    internal static float LerpAngle(float previous, float next, float alpha)
    {
        float turn = (next - previous) * BitConverter.Int32BitsToSingle(0x3b360b61);
        return (turn - MathF.Floor(turn + .5f)) * 360f * alpha + previous;
    }
    // CG_CalcEntityLerpPositions for a missile: prevState / nextState at cg.snap / cg.nextSnap serverTime, lerped by
    // cg.frameInterpolation (CG_InterpolateEntityPosition); an entity above 1023 evaluates its trajectory at cg.time.
    internal static (Vector3 Origin, Vector3 Angles) Pose(Entity entity, int time, in T6CgameLerp lerp, Func<string, float> gravity,
        bool ballistic = false)
    {
        float alpha = lerp.FrameInterpolation;
        int snapTime = lerp.SnapTime, nextSnapTime = lerp.NextSnapTime;
        var prev = entity.Previous; var next = entity.Current;
        Vector3 origin, angles;
        if (prev.Pos.Type == 10) throw new T6WeaponTrap(0x0043a3a0, "missile client physics trajectory requires the authored physics consumer");
        // Actual client469ad4..469adb calls CG_InterpolateEntityPosition7a0000
        // after ordinary trajectory evaluation for every normal entity slot.
        if (prev.Slot < 1024)
        {
            Vector3 a = Evaluate(prev.Pos, snapTime, gravity), b = Evaluate(next.Pos, nextSnapTime, gravity);
            origin = new((b.X - a.X) * alpha + a.X, (b.Y - a.Y) * alpha + a.Y, (b.Z - a.Z) * alpha + a.Z);
            a = Evaluate(prev.Angles, snapTime, gravity); b = Evaluate(next.Angles, nextSnapTime, gravity);
            angles = new(LerpAngle(a.X, b.X, alpha), LerpAngle(a.Y, b.Y, alpha), LerpAngle(a.Z, b.Z, alpha));
        }
        else { origin = Evaluate(prev.Pos, time, gravity); angles = Evaluate(prev.Angles, time, gravity); }
        if (ballistic)
        {
            Vector3 a = Evaluate(prev.Pos, snapTime, gravity);
            Vector3 av = Evaluate(prev.Pos, snapTime + 5, gravity) - a;
            Vector3 b = Evaluate(next.Pos, nextSnapTime, gravity);
            Vector3 bv = Evaluate(next.Pos, nextSnapTime + 5, gravity) - b;
            angles = T6GrenadeMath.VecToAngles(new((bv.X - av.X) * alpha + av.X,
                (bv.Y - av.Y) * alpha + av.Y, (bv.Z - av.Z) * alpha + av.Z));
            a = Evaluate(prev.Angles, snapTime, gravity); b = Evaluate(next.Angles, nextSnapTime, gravity);
            angles.Z = (b.Z - a.Z) * alpha + a.Z;
        }
        return (origin, angles);
    }
}
