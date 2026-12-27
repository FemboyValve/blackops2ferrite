using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    struct MissileAttractor
    {
        internal bool InUse, IsAttractor;
        internal int Entity;
        internal Vector3 Origin;
        internal float Strength, MaxDistance;
    }
    readonly MissileAttractor[] missileAttractors = new MissileAttractor[32];
    bool missileAttractorsInitialized;

    // Actual G_InitGame memset(attrGlob,0,0x380), 32 records of 28 bytes.
    internal void Missile_InitAttractors()
    { Array.Clear(missileAttractors); missileAttractorsInitialized = true; }

    void RequireMissileAttractors()
    {
        if (!missileAttractorsInitialized)
            throw Trap(0x008323b0, "Missile attractors require the actual G_InitGame table initialization");
    }

    void RegisterMissileAttractors()
    {
        Fn(0x006a3380, g => g.CreateMissileAttractor(true, true));
        Fn(0x004fb650, g => g.CreateMissileAttractor(true, false));
        Fn(0x004316e0, g => g.CreateMissileAttractor(false, true));
        Fn(0x0053e0b0, g => g.CreateMissileAttractor(false, false));
        Fn(0x00689d20, g =>
        {
            g.RequireMissileAttractors();
            int slot = GscVm.Scr_GetInt(g.inst, 0);
            if ((uint)slot >= 32) { GscVm.Scr_ParamError(g.inst, 0, "Invalid attractor or repulsor"); return; }
            g.missileAttractors[slot] = default;
        });
    }

    void CreateMissileAttractor(bool attracts, bool entityBound)
    {
        RequireMissileAttractors();
        int slot = Array.FindIndex(missileAttractors, item => !item.InUse);
        if (slot < 0) { GscVm.Scr_Error(inst, "Ran out of attractor/repulsors.  Max allowed: 32", false); return; }
        ref var item = ref missileAttractors[slot];
        item.IsAttractor = attracts;
        uint entity = 0;
        if (entityBound)
        {
            entity = Scr_GetEntity(0);
            if (!attracts) item.Entity = (ushort)mem.I32(entity + GE.s_number);
        }
        else
        {
            item.Entity = 1023;
            Span<float> origin = stackalloc float[3]; GscVm.Scr_GetVector(inst, 0, origin);
            item.Origin = new(origin[0], origin[1], origin[2]);
        }
        item.Strength = (float)GscVm.Scr_GetFloat(inst, 1);
        item.MaxDistance = (float)GscVm.Scr_GetFloat(inst, 2);
        // Paired client producers take the valid branch on unordered comparison.
        if (item.MaxDistance <= 0) { GscVm.Scr_ParamError(inst, 2, "maxDist must be greater than zero"); return; }
        if (entityBound)
        {
            if (attracts)
            {
                item.Entity = mem.I32(entity + GE.s_number);
                mem.U32(entity + GE.flags) |= 0x800000;
            }
        }
        item.InUse = true;
        GscVm.Scr_AddInt(inst, slot);
    }

    // Missile_FreeAttractorRefs005ad490. Clearing all fields prevents a newly
    // allocated entity in the same slot inheriting either attraction or repulsion.
    internal void Missile_FreeAttractorRefs(uint entity)
    {
        RequireMissileAttractors();
        int number = mem.I32(entity + GE.s_number);
        for (int i = 0; i < missileAttractors.Length; ++i)
            if (missileAttractors[i].InUse && missileAttractors[i].Entity == number)
                missileAttractors[i] = default;
    }

    bool Missile_HasAttractorRefs(uint entity)
    {
        if (!missileAttractorsInitialized) return false;
        int number = mem.I32(entity + GE.s_number);
        return Array.Exists(missileAttractors, item => item.InUse && item.Entity == number);
    }

    // Paired client008323b0 / recovered005ad890. Accumulate every eligible
    // source in slot order, then normalize once to authored projectile speed.
    internal void Missile_ApplyAttractorsRepulsors(uint missile)
    {
        RequireMissileAttractors();
        uint trajectory = missile + GE.s_lerp + GL.LerpEntityState.pos;
        Vector3 velocity = BotVector(trajectory + GL.trajectory_t.trDelta);
        float speed = MathF.Sqrt(velocity.Y * velocity.Y + velocity.X * velocity.X + velocity.Z * velocity.Z);
        float inverse = 1f / (speed > 0 ? speed : 1f);
        Vector3 forward = velocity * inverse;
        if (speed < 0.00001f) return;
        var def = WeaponDefs.Def(mem.U32(missile + GL.entityState_s.weapon));
        Vector3 origin = BotVector(trajectory + GL.trajectory_t.trBase), total = Vector3.Zero;
        foreach (var item in missileAttractors)
        {
            if (!item.InUse) continue;
            Vector3 target = item.Entity == 1023 ? item.Origin : BotVector(T6GameMemory.Ent(item.Entity) + GE.r_currentOrigin);
            Vector3 delta = target - origin;
            float ahead = delta.Y * forward.Y + delta.X * forward.X + delta.Z * forward.Z;
            if (!(ahead > 0)) continue;
            Vector3 perpendicular = new(forward.X * -ahead + delta.X,
                forward.Y * -ahead + delta.Y, forward.Z * -ahead + delta.Z);
            float distance = MathF.Sqrt(perpendicular.Y * perpendicular.Y + perpendicular.X * perpendicular.X + perpendicular.Z * perpendicular.Z);
            Vector3 direction = perpendicular * (1f / (distance > 0 ? distance : 1f));
            if (distance < 0.00001f)
            {
                if (item.IsAttractor) continue;
                direction = new(0, 0, -1);
            }
            if (!item.IsAttractor && direction.Z > 0) { direction = new(0, 0, -1); distance = 0; }
            float range = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X + delta.Z * delta.Z);
            if (range > item.MaxDistance) continue;
            float falloffStrength = (1f - range / item.MaxDistance) * item.Strength;
            float inverseAhead = 1f / ahead;
            float scale = MathF.Atan(MathF.Abs(distance) * inverseAhead) * 0.636620283126831f;
            if (!item.IsAttractor) scale -= 1f;
            scale *= falloffStrength;
            if (item.IsAttractor)
            {
                float limit = def.iProjectileSpeed * distance * inverseAhead * 20f;
                if (scale - limit >= 0) scale = limit;
            }
            total = new(direction.X * scale + total.X, direction.Y * scale + total.Y, direction.Z * scale + total.Z);
        }
        if (total == Vector3.Zero) return;
        Vector3 adjusted = new(total.X * .05f + velocity.X, total.Y * .05f + velocity.Y, total.Z * .05f + velocity.Z);
        float length = MathF.Sqrt(adjusted.X * adjusted.X + adjusted.Y * adjusted.Y + adjusted.Z * adjusted.Z);
        Vector3 normal = adjusted * (1f / (length > 0 ? length : 1f));
        BotWriteVector(trajectory + GL.trajectory_t.trDelta, normal * def.iProjectileSpeed);
        BotWriteVector(missile + GE.s_lerp + GL.LerpEntityState.apos + GL.trajectory_t.trBase, T6GrenadeMath.VecToAngles(normal));
    }
}
