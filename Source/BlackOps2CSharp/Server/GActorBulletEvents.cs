using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // WorldObject event listeners are independent of the native actor slots. A player bot is a sentient,
    // not an actor and does not receive these events merely because it is controlled by AI.
    sealed class AiEventListener { public int Entity; public uint Events; }
    readonly List<AiEventListener> aiEventListeners = [];
    internal Action<uint, uint, int, Vector3>? ActorBulletNotifyHook;

    internal void Actor_EventListener_Register(int entity, int eventType)
    {
        if ((uint)entity >= 1024 || (uint)eventType >= 28) throw new ArgumentOutOfRangeException();
        var listener = aiEventListeners.FirstOrDefault(l => l.Entity == entity);
        if (listener == null)
        {
            if (aiEventListeners.Count == 32) throw Com_Error(1, "AI event listener table is full");
            aiEventListeners.Add(listener = new AiEventListener { Entity = entity });
        }
        listener.Events |= 1u << eventType;
    }

    // actor_event_listeners.cpp 00797ac0: remove by swapping the last occupied entry into its slot.
    void Actor_EventListener_RemoveEntity(int entity)
    {
        int index = aiEventListeners.FindIndex(l => l.Entity == entity);
        if (index < 0) return;
        int last = aiEventListeners.Count - 1;
        aiEventListeners[index] = aiEventListeners[last]; aiEventListeners.RemoveAt(last);
    }

    // 00797b20: event-bit filtering, then a team test only for listeners with a sentient.
    int Actor_EventListener_Next(int index, int eventType, int teamFlags)
    {
        for (++index; index < aiEventListeners.Count; ++index)
        {
            var listener = aiEventListeners[index];
            if ((listener.Events & (1u << eventType)) == 0) continue;
            uint sentient = mem.U32(T6GameMemory.Ent(listener.Entity) + GL.gentity_t.sentient);
            if (sentient == 0 || (teamFlags & (1 << (mem.I32(sentient + 4) & 31))) != 0) return index;
        }
        return -1;
    }

    // 00788b50/00788ba0: exactly 32 actor slots, active flag bit 0, then sentient team.
    // No managed actor allocation path exists yet; an allocated actor's receiver remains a separate explicit gate.
    IEnumerable<uint> Actor_EventActors(int teams)
    {
        uint actors = LevelU32(GL.level_locals_t.actors);
        if (actors == 0)
        {
            if (LevelU32(GL.level_locals_t.num_actors) != 0)
                throw Trap(0x00788b50, "Actor_FirstActor: allocated actors have no actor slot storage");
            yield break;
        }
        for (uint i = 0; i < 32; ++i)
        {
            uint actor = actors + i * 0x2720; // Actor_NextActor retail IMUL stride, flags/ent/sentient +0/+4/+8.
            if ((mem.U8(actor) & 1) == 0) continue;
            uint sentient = mem.U32(actor + 8);
            if ((teams & (1 << (mem.I32(sentient + 4) & 31))) != 0) yield return actor;
        }
    }

    static int EnemyTeamFlags(int team) => team switch
    {
        0 or 9 => 0, 1 => 0x1fc, 2 => 0x1fa, 3 => 0x1f6, 4 => 0x1ee,
        5 => 0x1de, 6 => 0x1be, 7 => 0x17e, 8 => 0xfe,
        _ => throw new InvalidDataException($"Invalid sentient team {team}")
    };

    // ===== t6zm 00637890: Actor_EventListener_Notify(listener, originator, eventType, position) =====
    // An in-use listener gets (position, originator) under the type's name from d662a8; the types without a name
    // hold a null pointer there that retail dereferences.
    void Actor_EventListener_Notify(uint listener, uint originator, int eventType, Vector3 position)
    {
        if (mem.U8(listener + GE.r_inuse) == 0) return;
        string name = eventType switch
        {
            8 => "explode", 9 or 10 => "grenadedanger", 11 => "gunshot", 12 => "silenced_shot",
            15 or 16 => "bulletwhizby", 18 => "projectile_impact",
            _ => throw Trap(0x006378d0, $"AI event listener notify: event {eventType} has no name in d662a8 (retail dereferences null)"),
        };
        ActorBulletNotifyHook?.Invoke(listener, originator, eventType, position);
        Actor_AddEventVector(position);                                                         // 005b0980
        AddEntityOrUndefined(originator);                                                       // 0055b500 / 004898f0
        GscVm.Scr_NotifyNum(inst, mem.I32(listener + GE.s_number), 0, scr_const[name], 2);      // 0069f070
    }

    bool Actor_EventExcludes(uint actor, uint originator)
    {
        if (mem.U32(originator + GL.gentity_t.actor) == actor) return true;
        uint sentient = mem.U32(actor + 8);
        // sentient_t.scriptOwner is +8 (EntHandle number); exclude an actor owned by the originator.
        ushort owner = mem.U16(sentient + 8);
        return owner != 0 && T6GameMemory.Ent(owner - 1) == originator;
    }

    // Bullet_NotifyActor's point event: 00458d60 with the default radius.
    void Actor_BroadcastBulletPoint(uint originator, int eventType, int teams, Vector3 position) =>
        Actor_BroadcastPointEvent(originator, eventType, teams, position, 0f);

    // actor_events.cpp 00797f30: no event behind the line start; horizontal distance and strict height threshold.
    internal static bool BulletLineEventPosition(Vector3 listener, Vector3 start, Vector3 end, float radiusSq, float height, out Vector3 nearest)
    {
        Vector3 delta = end - start;
        Vector3 rel = listener - start;
        float along = Vector3.Dot(rel, delta);
        nearest = default;
        if (along < 0f) return false;
        float lengthSq = delta.LengthSquared();
        nearest = along < lengthSq ? start + delta * (along / lengthSq) : end;
        rel = listener - nearest;
        return rel.X * rel.X + rel.Y * rel.Y <= radiusSq && MathF.Abs(rel.Z) < MathF.Abs(height);
    }

    // Bullet_NotifyActor's line event: 006d6d90 as AI_EV_BULLET (15) with the default radius.
    void Actor_BroadcastBulletLine(uint originator, int teams, Vector3 start, Vector3 end) =>
        Actor_BroadcastLineEvent(originator, 15, teams, start, end, 0f);

    // Bullet_NofifyActor 00566120 (t6mp0081b2f0). Called for each traced segment, including misses.
    void Bullet_NofifyActor(T6BulletFireParams bp, uint attacker, Vector3 start, Vector3 end, uint weapon)
    {
        int team = mem.I32(mem.U32(attacker + GL.gentity_t.sentient) + 4);
        int teams = EnemyTeamFlags(team);
        if (bp.DamageMultiplier == 1f)
        {
            var variant = WeaponDefs.Variant(weapon);
            bool silenced = variant.bSilenced;
            if (!silenced && !variant.bIgnoreAttachments)
                foreach (var attachment in T6BgWeapons.Attachments(WeaponDefs, weapon))
                    if (attachment is { bSilenced: true }) { silenced = true; break; }
            Actor_BroadcastBulletPoint(attacker, silenced ? 12 : 11, teams, start);
        }
        Vector3 backwards = start - end;
        float length = backwards.Length();
        if (length <= 0f) length = 1f;
        Vector3 lineStart = start + backwards * (200f / length);
        if (DvarBoolOrFalse("ai_friendlySuppression")) teams = 0x1fe;
        else if (mem.U32(attacker + GE.client) != 0) teams |= 1 << (team & 31);
        Actor_BroadcastBulletLine(attacker, teams, lineStart, end);
    }

    [HudSuite("bullet-events")]
    static void BulletEventRegression(T6HudRig rig)
    {
        var g = rig.Game;
        // HudRig boots the client/catalog dvars, not G_InitGame's server registration.
        // Mirror the three recovered server declarations the event-radius consumer reads.
        g.Dvars.Dvar_RegisterFloat("ai_eventDistGunShot"u8, 2048f, 0f, 30000f, 0x3080, "");
        g.Dvars.Dvar_RegisterFloat("ai_eventDistSilencedShot"u8, 128f, 0f, 30000f, 0x3080, "");
        g.Dvars.Dvar_RegisterFloat("ai_eventDistBullet"u8, 96f, 0f, 30000f, 0x3080, "");
        Vector3 a = Vector3.Zero, b = new(100,0,0);
        rig.CheckEqual(BulletLineEventPosition(new(50,10,0), a,b,100,45,out var point), true, "line listener at inclusive horizontal radius receives event");
        rig.CheckEqual(point, new Vector3(50,0,0), "line listener receives closest position");
        rig.CheckEqual(BulletLineEventPosition(new(50,10.01f,0),a,b,100,45,out _),false,"line listener beyond radius is excluded");
        rig.CheckEqual(BulletLineEventPosition(new(50,0,45),a,b,100,45,out _),false,"line listener exactly at height is excluded");
        rig.CheckEqual(BulletLineEventPosition(new(-1,0,0),a,b,100,45,out _),false,"line listener behind start is excluded");
        rig.CheckEqual(BulletLineEventPosition(new(105,0,0),a,b,100,45,out point),true,"line listener past end uses endpoint");
        rig.CheckEqual(point,b,"line listener past end position");
        uint shooter = g.G_Spawn(), listener = g.G_Spawn();
        var events = new List<(int Event, Vector3 Position)>();
        try
        {
            g.G_SetOrigin(shooter,[0,0,0]); g.G_SetOrigin(listener,[50,0,0]);
            int number = g.mem.I32(listener + GE.s_number);
            g.Actor_EventListener_Register(number,11); g.Actor_EventListener_Register(number,15);
            g.ActorBulletNotifyHook = (ent,origin,eventType,position) => { if(ent==listener && origin==shooter) events.Add((eventType,position)); };
            g.Actor_BroadcastBulletPoint(shooter,11,2,Vector3.Zero);
            g.Actor_BroadcastBulletLine(shooter,2,a,b);
            rig.CheckEqual(events.Count,2,"registered ordinary entity receives real point and line VM notifications");
            if (events.Count > 0) rig.CheckEqual(events[0].Event,11,"point notification is gunshot");
            if (events.Count > 1)
            {
                rig.CheckEqual(events[1].Event,15,"line notification is bulletwhizby");
                rig.CheckEqual(events[1].Position,new Vector3(50,0,0),"line VM notification uses projected point");
            }
            g.Actor_EventListener_RemoveEntity(number);
            rig.CheckEqual(g.Actor_EventListener_Next(-1,11,2),-1,"entity cleanup removes listener bits");
        }
        finally
        {
            g.ActorBulletNotifyHook = null;
            g.G_FreeEntity(listener); g.G_FreeEntity(shooter);
        }
    }
}
