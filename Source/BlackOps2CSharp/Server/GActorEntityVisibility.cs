using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    uint Actor_GetTargetEntity(uint actor)
    {
        ushort handle = mem.U16(mem.U32(actor + 8) + 0x3c);
        return handle == 0 ? 0 : T6GameMemory.Ent(handle - 1);
    }

    float Actor_EntityFovDot(uint actor, uint entity) =>
        mem.F32(actor + (mem.I32(actor + 0xa50) == 0 || Actor_GetTargetEntity(actor) == entity ? 0x3fcu : 0x4c4u));

    // COMISS/JB includes unordered; ordinary C# '<' does not.
    static bool Actor_SightBelow(float left, float right) => left < right || float.IsNaN(left) || float.IsNaN(right);

    // ZM005c4ed0's sentient and reciprocal arms add Y before X. Keep this
    // separate from PointEx's X-before-Y arithmetic and its visitor view.
    bool Actor_EntityVisibilityPolicy(uint actor, float x, float y, float z, float fov, float maximum)
    {
        float squared = y * y + x * x;
        squared += z * z;
        if (maximum != 0f && (squared > maximum || squared > LevelF32(GL.level_locals_t.fFogOpaqueDistSqrd))) return false;
        if (fov != 0f)
        {
            Actor_UpdateEyeInformation(actor);
            float dot = mem.F32(actor + 0x254) * y + mem.F32(actor + 0x250) * x;
            dot += mem.F32(actor + 0x258) * z;
            if (dot < 0f || squared * fov * fov > dot * dot) return false;
        }
        return true;
    }

    // Complete ZM005c4ed0 within the non-vehicle domain. A vehicle requires
    // GetVehicleLookAtPosition00909d50; fail before any eye/cache/trace writes.
    bool Actor_CanSeeEntityEx(uint actor, uint entity, float fovDot, float maxDistanceSquared,
        ReadOnlySpan<float> activeView = default, IReadOnlyList<T6ColPrim>? activePrimitives = null)
    {
        if (mem.U32(entity + GL.gentity_t.vehicle) != 0)
            throw Trap(0x00909d50, "Actor_CanSeeEntityEx: vehicle look-at correction is not ported");
        if (activePrimitives != null)
            ValidateSightPrimitives(new SightContext(0, Primitives: activePrimitives));
        uint candidate = mem.U32(entity + GL.gentity_t.sentient);
        Span<float> destination = stackalloc float[3];
        Span<float> origin = stackalloc float[3];
        bool visible;
        if (candidate == 0)
        {
            if (G_DObjGetWorldTagPos(entity, scr_const["tag_eye"], out Vector3 tag))
            {
                destination[0] = tag.X; destination[1] = tag.Y; destination[2] = tag.Z;
            }
            else Entity_GetShootAtPos(entity).CopyTo(destination);
            visible = Actor_CanSeePointEx(actor, destination, fovDot, maxDistanceSquared,
                mem.I32(entity + GE.s_number), activeView, activePrimitives);
        }
        else
        {
            Sentient_PreflightEye(candidate);
            _ = Actor_SentientInfo(actor, candidate);
            Sentient_GetEye(candidate).CopyTo(destination);
            Actor_UpdateEyeInformation(actor);
            for (uint k = 0; k < 3; ++k) origin[(int)k] = mem.F32(actor + 0x244 + k * 4);
            float fov = Actor_RequiresFovCheck(actor, candidate) ? fovDot : 0f;
            float maximum = mem.F32(candidate + 0x24) * mem.F32(candidate + 0x24);
            if (Actor_SightBelow(maxDistanceSquared - maximum, 0f)) maximum = maxDistanceSquared;
            visible = Actor_EntityVisibilityPolicy(actor, destination[0] - origin[0], destination[1] - origin[1],
                destination[2] - origin[2], fov, maximum) &&
                Actor_SightTrace(actor, origin, destination, mem.I32(entity + GE.s_number), activePrimitives);
        }
        float normalFov = Actor_EntityFovDot(actor, entity);
        bool publish;
        if (visible)
            publish = !Actor_SightBelow(fovDot, normalFov) && !Actor_SightBelow(mem.F32(actor + 0x400), maxDistanceSquared);
        else
        {
            if (Actor_SightBelow(normalFov, fovDot) || Actor_SightBelow(maxDistanceSquared, mem.F32(actor + 0x400))) return false;
            publish = true;
        }
        if (candidate != 0 && publish) Actor_UpdateVisCache(actor, entity, visible);
        if (!visible) return false;
        uint otherActor = mem.U32(entity + GL.gentity_t.actor);
        if (otherActor != 0)
        {
            uint self = mem.U32(actor + 8);
            float maximum = mem.F32(self + 0x24) * mem.F32(self + 0x24);
            if (Actor_SightBelow(mem.F32(otherActor + 0x400) - maximum, 0f)) maximum = mem.F32(otherActor + 0x400);
            bool otherVisible = !Actor_RequiresFovCheck(otherActor, self) ||
                Actor_EntityVisibilityPolicy(otherActor, origin[0] - destination[0], origin[1] - destination[1],
                    origin[2] - destination[2], Actor_EntityFovDot(otherActor, mem.U32(actor + 4)), maximum);
            Actor_UpdateVisCache(otherActor, mem.U32(actor + 4), otherVisible);
        }
        return true;
    }

    // Complete ZM00638900: equality at the expiry boundary retains the cache.
    bool Actor_CanSeeSentient(uint actor, uint candidate, int latency)
    {
        uint info = Actor_SentientInfo(actor, candidate);
        int timestamp = mem.I32(info + 4);
        if (timestamp != 0 && unchecked(timestamp + latency) >= level_time) return mem.U8(info) != 0;
        uint entity = mem.U32(candidate);
        return Actor_CanSeeEntityEx(actor, entity, Actor_EntityFovDot(actor, entity), mem.F32(actor + 0x400));
    }

    // Complete ZM00438d10. Last-known displacement uses the native x87
    // double intermediates, whereas reaction-radius tests use SSE floats.
    void Actor_CheckNewEnemyReaction(uint actor, uint candidate)
    {
        if (mem.I32(candidate + 4) == mem.I32(mem.U32(actor + 8) + 4)) return;
        uint info = Actor_SentientInfo(actor, candidate), entity = mem.U32(actor + 4);
        if (mem.U8(info + 0x18) != 0 || unchecked(level_time - mem.I32(entity + 0x22c)) < 2000) return;
        int combatMode = mem.I32(actor + 0xa04);
        if ((combatMode == 3 || combatMode == 4) && !Actor_CanSeeSentient(actor, candidate, 250)) return;
        uint other = mem.U32(candidate);
        float px = mem.F32(other + GE.r_currentOrigin), py = mem.F32(other + GE.r_currentOrigin + 4), pz = mem.F32(other + GE.r_currentOrigin + 8);
        float x = px - mem.F32(entity + GE.r_currentOrigin), y = py - mem.F32(entity + GE.r_currentOrigin + 4), z = pz - mem.F32(entity + GE.r_currentOrigin + 8);
        float horizontal = y * y + x * x, ambush = mem.F32(candidate + 0x28);
        bool ambushNear = ambush != 0f && !(horizontal + z * z > ambush);
        if (!ambushNear && (horizontal > mem.F32(actor + 0xa3c) || z * z > 6400f)) return;
        int known = mem.I32(info + 0x10);
        bool react = mem.I32(actor + 0xa00) < 2 && (known == 0 || unchecked(level_time - known) > 10000);
        if (!react)
        {
            T6View.AngleVectors(new(mem.F32(entity + GE.r_currentAngles), mem.F32(entity + GE.r_currentAngles + 4), mem.F32(entity + GE.r_currentAngles + 8)), out var forward, out _, out _);
            double dx = (double)px - mem.F32(info + 0x1c), dy = (double)py - mem.F32(info + 0x20), dz = (double)pz - mem.F32(info + 0x24);
            if (known != 0 && !(dx * dx + dy * dy + dz * dz > 40000.0)) return;
            if (!(forward.Y * y + forward.X * x < 0.3f)) return;
        }
        mem.U8(info + 0x18) = 1;
        mem.F32(actor + 0xa40) = px; mem.F32(actor + 0xa44) = py; mem.F32(actor + 0xa48) = pz;
    }

    // Complete ZM005a0b40, preserving reaction-before-information ordering.
    void Actor_GetPerfectInfo(uint actor, uint candidate)
    {
        Actor_CheckNewEnemyReaction(actor, candidate);
        Actor_RecordKnownSentientPosition(actor, candidate);
    }

    // Complete ZM006724c0. Publish visibility before reaction's reentrant
    // CanSeeSentient reads it; the current-target notification precedes combat.
    void Actor_UpdateVisCache(uint actor, uint entity, bool visible)
    {
        uint candidate = mem.U32(entity + GL.gentity_t.sentient), info = Actor_SentientInfo(actor, candidate);
        bool previous = mem.U8(info) != 0;
        ushort notification = visible && !previous && Actor_GetTargetEntity(actor) == entity ? scr_const["enemy_visible"] : (ushort)0;
        Actor_StoreVisibilityRecord(actor, candidate, visible);
        if (!visible) return;
        if (!previous && Actor_GetTargetEntity(actor) == entity)
        {
            GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, notification, 0);
            mem.I32(actor + 0xa00) = 3;
        }
        mem.I32(info + 0x14) = 0;
        Actor_GetPerfectInfo(actor, candidate);
    }
}
