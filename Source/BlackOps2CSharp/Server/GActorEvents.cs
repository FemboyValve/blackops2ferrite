using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// The AI event system: point and line events broadcast to the live actors of the receiving teams and to the script
// event listeners (GActorBulletEvents.cs owns the listener table and the actor iteration), and the actors' reactions.
internal sealed partial class T6ServerGame
{
    // ===== t6zm c7ba18: the AI event info table {name, dvar_t**, defaultHeight}, 12 bytes per event type =====
    // The radius dvars and heights by type; types without a dvar hold a null pointer (retail dereferences it).
    // 17 (bullet_react) points at 0x21c569c, a dvar slot no recovered registration names.
    static string? Actor_EventDistanceDvar(int eventType) => eventType switch
    {
        2 => "ai_eventDistFootstep", 3 => "ai_eventDistFootstepLite", 4 => "ai_eventDistNewEnemy",
        5 => "ai_eventDistPain", 6 => "ai_eventDistReact", 7 => "ai_eventDistDeath", 8 => "ai_eventDistExplosion",
        9 => "ai_eventDistGrenadePing", 10 => "ai_eventDistProjPing", 11 => "ai_eventDistGunShot",
        12 => "ai_eventDistSilencedShot", 15 or 16 => "ai_eventDistBullet", 18 => "ai_eventDistProjImpact",
        21 or 22 or 23 or 26 => "ai_eventDistBadPlace",
        _ => null,
    };

    static float Actor_EventDefaultHeight(int eventType) => eventType switch
    {
        15 or 16 or 17 or 18 => 45f,
        _ => throw Trap(0x00c7ba20, $"AI event {eventType}: the event table height of this type is not recovered"),
    };

    // A zero radius takes the type's dvar, squared through x87 (fmul st0,st0; fstp float): the exact product of two
    // floats rounded once to float, which is the float product. Any other radius is used as the squared radius.
    float Actor_EventRadiusSquared(int eventType, float radius, uint site)
    {
        if (!(radius == 0f)) return radius;                                                     // ucomiss / lahf / jp
        if (eventType == 17)
            throw Trap(site, "AI event 17 (bullet_react): its radius dvar (0x21c569c) is not recovered");
        string? name = Actor_EventDistanceDvar(eventType);
        if (name == null)
            throw Trap(site, $"AI event {eventType}: the event table holds no radius dvar (retail dereferences null)");
        if (Dvar(name) == null)
            throw Trap(site, $"AI event {eventType}: the radius dvar '{name}' is not registered");
        float value = DvarFloat(name);                                                          // 005ff860
        return value * value;
    }

    // ===== t6zm 00458d60: Actor_BroadcastPointEvent(originator @ECX, eventType @EDX, teamFlags, position, radius) =====
    void Actor_BroadcastPointEvent(uint originator, int eventType, int teamFlags, Vector3 position, float radius)
    {
        if (teamFlags == 0)
        {
            uint sentient = mem.U32(originator + GL.gentity_t.sentient);
            if (sentient == 0) return;
            teamFlags = EnemyTeamFlags(mem.I32(sentient + 4));                                  // 00458d86 00409e20
            if (teamFlags == 0) return;
        }
        float radiusSq = Actor_EventRadiusSquared(eventType, radius, 0x00458dab);
        // 00458e0f: the second scriptOwner exclusion tests the (by now never zero) team mask and is dead code.
        foreach (uint actor in Actor_EventActors(teamFlags))                                    // 005f49e0 / 004e37f0
        {
            if (Actor_EventExcludes(actor, originator)) continue;
            float distanceSq = Actor_EventDistanceSquared(position, mem.U32(actor + 4));
            if (radiusSq >= distanceSq)                                                         // comiss / jb
                Actor_ReceivePointEvent(actor, originator, eventType, position, distanceSq, radiusSq);   // 00458e99 006cf850
        }
        for (int index = Actor_EventListener_Next(-1, eventType, teamFlags); index >= 0;        // 008fde00 -> 005fc280
             index = Actor_EventListener_Next(index, eventType, teamFlags))
        {
            uint listener = T6GameMemory.Ent(aiEventListeners[index].Entity);                   // 0042c040
            if (radiusSq >= Actor_EventDistanceSquared(position, listener))
                Actor_EventListener_Notify(listener, originator, eventType, position);          // 00458f1b 00637890
        }
    }

    // ((py - oy)^2 + (px - ox)^2) + (pz - oz)^2 against the entity's current origin, in the broadcaster's order.
    float Actor_EventDistanceSquared(Vector3 position, uint entity)
    {
        float x = position.X - mem.F32(entity + GE.r_currentOrigin);
        float y = position.Y - mem.F32(entity + GE.r_currentOrigin + 4);
        float z = position.Z - mem.F32(entity + GE.r_currentOrigin + 8);
        float distance = y * y + x * x;
        return distance + z * z;
    }

    // ===== t6zm 006cf850: Actor_ReceivePointEvent(actor @ECX, originator @EDX, eventType, position, distSq, radiusSq) =====
    void Actor_ReceivePointEvent(uint actor, uint originator, int eventType, Vector3 position, float distanceSq, float radiusSq)
    {
        switch (eventType)                                                                      // table 006cf964
        {
            case 2: case 3:                                                                     // footstep, footstep_lite
            {
                uint sentient = Actor_EventOriginatorSentient(originator, 0x006cf86e);
                if (Actor_KnownPositionStale(actor, sentient))                                  // 00450440
                    Actor_UpdateKnownPosition(actor, sentient, position);                       // 004dbcf0
                return;
            }
            case 4:                                                                             // new_enemy: 008fde20
                Actor_ReceiveNewEnemyEvent(actor, Actor_EventOriginatorSentient(originator, 0x006cf899));
                return;
            case 5:                                                                             // pain
                if (Actor_EventAttackerKnown(originator, actor, position))                     // 008fdfe0
                    Actor_ReceivePainEvent(actor, Actor_EventLastAttackerSentient(originator)); // 008fde70
                return;
            case 7:                                                                             // death
                if (Actor_EventAttackerKnown(originator, actor, position))
                    Actor_GetPerfectInfo(actor, Actor_EventLastAttackerSentient(originator));   // 005a0b40
                return;
            case 8:                                                                             // explosion
                Actor_ReceiveExplosionEvent(actor, originator, position);                      // 008fdeb0
                return;
            case 11: case 12:                                                                   // gunshot, silenced_shot
                if (originator == mem.U32(actor + 4)) return;
                {
                    uint sentient = Actor_EventOriginatorSentient(originator, 0x006cf941);
                    if (Actor_KnownPositionStale(actor, sentient))
                        Actor_GetPerfectInfo(actor, sentient);                                  // 006cf958 005a0b40
                }
                return;
            // 6 react, 9 grenade_ping: no reaction; 10 projectile_ping only stores the originator's +1a0 word in a
            // dead argument slot; every other type is outside the table.
        }
    }

    // The reactions read originator->sentient unconditionally; a sentient-less originator is a retail null read.
    uint Actor_EventOriginatorSentient(uint originator, uint site)
    {
        uint sentient = mem.U32(originator + GL.gentity_t.sentient);
        if (sentient == 0)
            throw Trap(site, "Actor_ReceivePointEvent: the event's originator has no sentient (retail reads through null)");
        return sentient;
    }

    // g_entities[originator->sentient->lastAttacker - 1].sentient (006cf8c5: the handle times 0x31c into the entity
    // array's sentient field); 008fdfe0 has already proven the handle and that sentient non-zero.
    uint Actor_EventLastAttackerSentient(uint originator)
    {
        ushort handle = mem.U16(mem.U32(originator + GL.gentity_t.sentient) + 0x34);
        return mem.U32(T6GameMemory.Ent(handle - 1) + GL.gentity_t.sentient);
    }

    // ===== t6zm 00450440: Actor_KnownPositionStale(actor @ECX, sentient @EDX) =====
    // True when the known position was never set (<= 0) or is at least two seconds old.
    bool Actor_KnownPositionStale(uint actor, uint sentient)
    {
        int time = mem.I32(Actor_SentientInfo(actor, sentient) + 0x10);
        return time <= 0 || unchecked(level_time - time) >= 2000;
    }

    // ===== t6zm 004dbcf0: Actor_UpdateKnownPosition(actor @ECX, sentient @EDX, position) =====
    // Only a known position more than ten seconds old is replaced; the node is cleared.
    void Actor_UpdateKnownPosition(uint actor, uint sentient, Vector3 position)
    {
        uint info = Actor_SentientInfo(actor, sentient);                                        // 0068da50
        if (unchecked(level_time - mem.I32(info + 0x10)) <= 10000) return;
        mem.I32(info + 0x10) = level_time;
        mem.F32(info + 0x1c) = position.X;                                                      // fld / fstp
        mem.F32(info + 0x20) = position.Y;
        mem.F32(info + 0x24) = position.Z;
        mem.U32(info + 0x28) = 0;
    }

    // ===== t6zm 008fdfe0: Actor_EventAttackerKnown(originator @ECX, actor, position) =====
    // The originator's last attacker must be a live sentient's entity; a quietly dying actor originator's event is
    // only heard by a receiver that has the position in its field of view.
    bool Actor_EventAttackerKnown(uint originator, uint actor, Vector3 position)
    {
        ushort handle = mem.U16(mem.U32(originator + GL.gentity_t.sentient) + 0x34);
        if (handle == 0 || mem.U32(T6GameMemory.Ent(handle - 1) + GL.gentity_t.sentient) == 0) return false;
        uint source = mem.U32(originator + GL.gentity_t.actor);
        if (source != 0 && mem.U8(source + 0x208) != 0)                                         // painDeath.dieQuietly
            return Actor_PointInFov(actor, position);                                           // 0048a810
        return true;
    }

    // ===== t6zm 0048a810: Actor_PointInFov(actor @ECX, point @EDX) =====
    // The 2D eye direction against the 2D eye-to-point direction, strictly above the cosine of the actor's field of
    // view (+4c4 with a threatening enemy, else +3fc). The eye is refreshed before and after reading the direction.
    bool Actor_PointInFov(uint actor, Vector3 point)
    {
        Actor_UpdateEyeInformation(actor);                                                      // 0090a0d0
        float directionX = mem.F32(actor + 0x250), directionY = mem.F32(actor + 0x254);
        Actor_UpdateEyeInformation(actor);
        float x = point.X - mem.F32(actor + 0x244), y = point.Y - mem.F32(actor + 0x248);
        float length = MathF.Sqrt(y * y + x * x);
        if (-length >= 0f) length = 1f;                                                         // comiss / jb
        float inverse = 1f / length;
        float dot = y * inverse * directionY + x * inverse * directionX;
        float fov = mem.I32(actor + 0xa50) != 0 ? mem.F32(actor + 0x4c4) : mem.F32(actor + 0x3fc);
        return dot > fov;
    }

    // ===== t6zm 008fde70: Actor_ReceivePainEvent(actor @ECX, attacker sentient @EDI) =====
    void Actor_ReceivePainEvent(uint actor, uint attacker)
    {
        mem.I32(Actor_SentientInfo(actor, attacker) + 0xc) = level_time;                        // iLastAttackMeTime
        Actor_GetPerfectInfo(actor, attacker);                                                  // 005a0b40
    }

    // ===== t6zm 008fdf90: Actor_ReceiveSuppressionEvent(actor @ECX, originator @EDI) =====
    void Actor_ReceiveSuppressionEvent(uint actor, uint originator)
    {
        uint sentient = mem.U32(originator + GL.gentity_t.sentient);
        if (sentient == 0) return;
        mem.I32(Actor_SentientInfo(actor, sentient) + 0xc) = level_time;
        Actor_GetPerfectInfo(actor, sentient);                                                  // 008fdfd0 005a0b40
    }

    // ===== t6zm 008fdeb0: Actor_ReceiveExplosionEvent(actor @EDI, originator @ESI, position) =====
    // Unless the actor ignores explosions: an enemy originator within 512 units is perfectly known, a farther one's
    // position is heard; the actor becomes at least alert (00447900). The "explode" notify (originator, position) is
    // sent either way.
    void Actor_ReceiveExplosionEvent(uint actor, uint originator, Vector3 position)
    {
        if (mem.U8(actor + 0xa7c) == 0)                                                         // threat.ignoreExplosionEvents
        {
            if (originator != 0)
            {
                uint sentient = mem.U32(originator + GL.gentity_t.sentient);
                if (sentient != 0 && Sentient_IsEnemyTeam(mem.U32(actor + 8), sentient))       // 005681d0
                {
                    uint entity = mem.U32(actor + 4);
                    float x = mem.F32(originator + GE.r_currentOrigin) - mem.F32(entity + GE.r_currentOrigin);
                    float y = mem.F32(originator + GE.r_currentOrigin + 4) - mem.F32(entity + GE.r_currentOrigin + 4);
                    float z = mem.F32(originator + GE.r_currentOrigin + 8) - mem.F32(entity + GE.r_currentOrigin + 8);
                    float distanceSq = y * y + x * x;
                    distanceSq += z * z;
                    if (262144f > distanceSq)                                                   // c2cd6c, comiss / jbe
                        Actor_GetPerfectInfo(actor, sentient);
                    else
                        Actor_UpdateKnownPosition(actor, sentient, position);                   // 004dbcf0
                }
            }
            if (mem.I32(actor + 0xa00) < 2) mem.I32(actor + 0xa00) = 2;                         // 00447900
        }
        AddEntityOrUndefined(originator);                                                       // 0055b500 / 004898f0
        Actor_AddEventVector(position);                                                         // 005b0980
        GscVm.Scr_NotifyNum(inst, mem.I32(mem.U32(actor + 4) + GE.s_number), 0, scr_const["explode"], 2);   // 0069f070
    }

    // ===== t6zm 005b0980: Scr_AddVector of a sanitized copy: a component with an all-ones exponent becomes 0 =====
    void Actor_AddEventVector(Vector3 position)
    {
        static float Finite(float value) => (BitConverter.SingleToUInt32Bits(value) & 0x7f800000) == 0x7f800000 ? 0f : value;
        GscVm.Scr_AddVector(inst, [Finite(position.X), Finite(position.Y), Finite(position.Z)]);   // 0053e600
    }

    // ===== t6zm 006d6d90: Actor_BroadcastLineEvent(originator @ECX, eventType, teamFlags, start, end, radius) =====
    // A receiver hears the line at its closest point (never behind the start, clamped to the end) within the
    // horizontal radius and strictly inside the type's height; an actor's height is measured from its mid-height.
    void Actor_BroadcastLineEvent(uint originator, int eventType, int teamFlags, Vector3 start, Vector3 end, float radius)
    {
        if (teamFlags == 0)
        {
            uint sentient = mem.U32(originator + GL.gentity_t.sentient);
            if (sentient == 0) return;
            teamFlags = EnemyTeamFlags(mem.I32(sentient + 4));                                  // 006d6db2 00409e20
            if (teamFlags == 0) return;
        }
        float radiusSq = Actor_EventRadiusSquared(eventType, radius, 0x006d6de0);
        float height = Actor_EventDefaultHeight(eventType);                                     // c7ba20
        float dx = end.X - start.X, dy = end.Y - start.Y, dz = end.Z - start.Z;
        float lengthSq = dx * dx + dy * dy;
        lengthSq += dz * dz;
        // 006d6fbe: (c7b944 + c7b950) * 0.5 = (0 + 48) * 0.5, the actor's mid-height above its origin.
        float midHeight = (0f + 48f) * 0.5f;
        foreach (uint actor in Actor_EventActors(teamFlags))                                    // 005f49e0 / 004e37f0
        {
            if (Actor_EventExcludes(actor, originator)) continue;                               // 006d6eb3: dead second test
            uint entity = mem.U32(actor + 4);
            if (!Actor_LineEventClosest(entity, start, end, dx, dy, dz, lengthSq, out Vector3 closest, out float horizontalSq))
                continue;
            float zDelta = midHeight + (mem.F32(entity + GE.r_currentOrigin + 8) - closest.Z);
            if (!(radiusSq >= horizontalSq) || !(MathF.Abs(height) > MathF.Abs(zDelta))) continue;
            if (eventType < 15) continue;
            if (eventType <= 16)
            {
                if (originator != entity) Actor_ReceiveSuppressionEvent(actor, originator);     // 006d702c 008fdf90
            }
            else if (eventType == 18 && mem.U8(actor + 0xa7c) == 0)
                Actor_ReceiveSuppressionEvent(actor, originator);
        }
        for (int index = Actor_EventListener_Next(-1, eventType, teamFlags); index >= 0;        // 008fde00 -> 005fc280
             index = Actor_EventListener_Next(index, eventType, teamFlags))
        {
            uint listener = T6GameMemory.Ent(aiEventListeners[index].Entity);                   // 0042c040
            if (!Actor_LineEventClosest(listener, start, end, dx, dy, dz, lengthSq, out Vector3 closest, out float horizontalSq))
                continue;
            float zDelta = mem.F32(listener + GE.r_currentOrigin + 8) - closest.Z;
            if (radiusSq >= horizontalSq && MathF.Abs(height) > MathF.Abs(zDelta))
                Actor_EventListener_Notify(listener, originator, eventType, closest);           // 006d717f 00637890
        }
    }

    // The projection of the entity's current origin onto the segment, in the broadcaster's operation order.
    bool Actor_LineEventClosest(uint entity, Vector3 start, Vector3 end, float dx, float dy, float dz, float lengthSq,
        out Vector3 closest, out float horizontalSq)
    {
        float ox = mem.F32(entity + GE.r_currentOrigin), oy = mem.F32(entity + GE.r_currentOrigin + 4),
            oz = mem.F32(entity + GE.r_currentOrigin + 8);
        float along = (ox - start.X) * dx + (oy - start.Y) * dy;
        along += (oz - start.Z) * dz;
        closest = default;
        horizontalSq = 0f;
        if (!(along >= 0f)) return false;                                                       // comiss / jb
        if (along >= lengthSq)
            closest = end;
        else
        {
            float t = along / lengthSq;
            closest = new Vector3(t * dx + start.X, t * dy + start.Y, t * dz + start.Z);
        }
        float x = ox - closest.X, y = oy - closest.Y;
        horizontalSq = y * y + x * x;
        return true;
    }
}
