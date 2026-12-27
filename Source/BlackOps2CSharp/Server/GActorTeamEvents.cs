using System.Numerics;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    float Actor_NewEnemyRadiusSquared()
    {
        if (Dvar("ai_eventDistNewEnemy") == null)
            throw Trap(0x00458dbe, "NEW_ENEMY requires the original registered event-distance dvar");
        float radius = DvarFloat("ai_eventDistNewEnemy");
        return (float)((double)radius * radius);
    }

    // ZM00690810 ->00458d60, restricted to the authenticated event4 owner.
    // The wrapper always supplies an explicit own-team mask and radius zero.
    IEnumerable<uint> Actor_NewEnemyRecipients(uint self)
    {
        uint entity = mem.U32(self);
        Vector3 position = EntOrigin(entity);
        int teams = 1 << (mem.I32(self + 4) & 31);
        // Original default-distance branch squares the float through x87.
        float squared = Actor_NewEnemyRadiusSquared();
        foreach (uint actor in Actor_EventActors(teams))
        {
            if (Actor_EventExcludes(actor, entity)) continue;
            Vector3 origin = EntOrigin(mem.U32(actor + 4));
            float x = position.X - origin.X, y = position.Y - origin.Y, z = position.Z - origin.Z;
            float distance = y * y + x * x;
            distance += z * z;
            if (distance <= squared) yield return actor; // unordered COMISS/JB rejects.
        }
    }

    IEnumerable<uint> Actor_NewEnemyListeners(uint self)
    {
        Vector3 position = EntOrigin(mem.U32(self));
        int teams = 1 << (mem.I32(self + 4) & 31);
        float squared = Actor_NewEnemyRadiusSquared();
        for (int index = Actor_EventListener_Next(-1, 4, teams); index >= 0; index = Actor_EventListener_Next(index, 4, teams))
        {
            uint entity = T6GameMemory.Ent(aiEventListeners[index].Entity);
            Vector3 origin = EntOrigin(entity);
            float x = position.X - origin.X, y = position.Y - origin.Y, z = position.Z - origin.Z;
            float distance = y * y + x * x;
            distance += z * z;
            if (distance <= squared && mem.U8(entity + GE.r_inuse) != 0) yield return entity;
        }
    }

    uint Actor_NewEnemyTarget(uint self)
    {
        ushort handle = mem.U16(self + 0x3c);
        if (handle == 0) throw Trap(0x008fde20, "NEW_ENEMY reception requires the original current target");
        uint target = mem.U32(T6GameMemory.Ent(handle - 1) + GL.gentity_t.sentient);
        if (target == 0) throw Trap(0x008fde20, "NEW_ENEMY reception requires a real target sentient");
        return target;
    }

    // ZM006cf899 ->008fde20: source actor copies its target's actual inline
    // info; a nonactor source invokes reaction before known-position publication.
    void Actor_ReceiveNewEnemyEvent(uint actor, uint self)
    {
        uint target = Actor_NewEnemyTarget(self);
        uint source = mem.U32(mem.U32(self) + GL.gentity_t.actor);
        if (source == 0) Actor_GetPerfectInfo(actor, target);
        else
        {
            _ = Actor_SentientInfo(source, target);
            uint pool = LevelU32(GL.level_locals_t.sentients);
            Actor_ReceiveSentientInfo(actor, source, (int)((target - pool) / SentientSize));
        }
    }

    void Actor_PreflightNewEnemyTeamEvent(uint self)
    {
        foreach (uint actor in Actor_NewEnemyRecipients(self))
        {
            uint target = Actor_NewEnemyTarget(self);
            _ = Actor_SentientInfo(actor, target);
            uint source = mem.U32(mem.U32(self) + GL.gentity_t.actor);
            if (source != 0) _ = Actor_SentientInfo(source, target);
            else Actor_PreflightPerfectInfo(actor, target);
        }
        foreach (uint listener in Actor_NewEnemyListeners(self))
            throw Trap(0x00637890, "NEW_ENEMY script listener has no authenticated original event-table constant");
    }

    void Actor_BroadcastNewEnemyTeamEvent(uint self)
    {
        Actor_PreflightNewEnemyTeamEvent(self);
        foreach (uint actor in Actor_NewEnemyRecipients(self)) Actor_ReceiveNewEnemyEvent(actor, self);
        Vector3 position = EntOrigin(mem.U32(self));
        foreach (uint listener in Actor_NewEnemyListeners(self))
            Actor_EventListener_Notify(listener, mem.U32(self), 4, position);
    }

    // Preflight the actual reaction's visibility branch without publishing
    // reaction, eye cache, trace count or known-position changes.
    void Actor_PreflightPerfectInfo(uint actor, uint candidate)
    {
        uint info = Actor_SentientInfo(actor, candidate), entity = mem.U32(actor + 4);
        if (mem.I32(candidate + 4) == mem.I32(mem.U32(actor + 8) + 4) ||
            mem.U8(info + 0x18) != 0 || unchecked(level_time - mem.I32(entity + 0x22c)) < 2000) return;
        int mode = mem.I32(actor + 0xa04);
        if (mode != 3 && mode != 4) return;
        int timestamp = mem.I32(info + 4);
        if (timestamp != 0 && unchecked(timestamp + 250) >= level_time) return;
        uint other = mem.U32(candidate);
        if (mem.U32(other + GL.gentity_t.vehicle) != 0)
            throw Trap(0x00909d50, "NEW_ENEMY preflight: vehicle look-at correction is not ported");
        Sentient_PreflightEye(candidate);
        _ = scr_const["tag_eye"];
        _ = scr_const["enemy_visible"];
        _ = DvarFloat("ai_foliageSeeThroughDist");
        uint reciprocal = mem.U32(other + GL.gentity_t.actor);
        if (reciprocal != 0) _ = Actor_SentientInfo(reciprocal, mem.U32(actor + 8));
        // Eye dispatch validation alone cannot authenticate all posed-tag and
        // linked-entity collision consumers. Keep this unsupported transaction
        // boundary before publishing any other recipient's information.
        throw Trap(0x005c4ed0, "NEW_ENEMY stale combat sight requires complete pose and world-query preflight");
    }
}
