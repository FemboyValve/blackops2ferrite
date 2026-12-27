using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// g_trigger_mp: trigger_damage. A brush (or a script-spawned cylinder) that takes damage instead of touches: G_Damage
// leaves its health alone and runs its pain / die handlers (entityHandlers[7]), a bullet's or a melee's segment
// (G_CheckHitTriggerDamage) and a grenade's flight segment (G_GrenadeTouchTriggerDamage) that cross it notify "damage"
// and activate it, and useby runs its use handler. An activation that passes the trigger's means-of-death filter
// (spawnflags), its threshold (one hit's damage) and its accumulate (damage summed below 32000 health) queues the
// "trigger" notify (G_Trigger) and, with a "wait" <= 0 (spawnflags 0x200), runs codescripts/delete on it.
//   gentity_t +0x22c: threshold, +0x230: accumulate (the trigger's member of the entity union).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const uint TD_threshold = 0x22c, TD_accumulate = 0x230;
    const uint TriggerDamagePainAddress = 0x005554d0, TriggerDamageDieAddress = 0x0052bd50, TriggerDamageUseAddress = 0x00575740;

    // ===== t6mp 005b42d0: SP_trigger_damage (server 005ff120) =====
    // The map's spawn (G_CallSpawn) passes level.spawnVar, valid; the script's `spawn` (G_CallSpawnEntity) passes NULL. The port
    // tells them apart by spawnVarsValid (false once the map's entities are parsed), so the branch of a non-NULL but
    // invalid set (a radiant live update, 005b43dd) is the script's here: it differs only in reading "wait".
    void SP_trigger_damage(uint self)
    {
        bool spawnVars = spawnVarsValid;                                                        // 005b42d6..005b42dd
        if (spawnVars)
        {
            G_SpawnInt("accumulate", "0", out int accumulate);                                  // 005b42f5 0040ff20
            mem.I32(self + TD_accumulate) = accumulate;
            G_SpawnInt("threshold", "0", out int threshold);                                    // 005b430c
            mem.I32(self + TD_threshold) = threshold;
        }
        else
        {
            if (GscVm.Scr_GetNumParam(inst) < 5)                                                // 005b4318 006bc560
                GscVm.Scr_Error(inst, "USAGE: spawn( \"trigger_damage\", <origin>, <spawnflags>, <radius>, <height> )", false);   // 005b432e
            float radius = (float)GscVm.Scr_GetFloat(inst, 3);                                  // 005b433a 00581e50
            float height = (float)GscVm.Scr_GetFloat(inst, 4);                                  // 005b4347
            mem.F32(self + GE.r_mins) = -radius;                                                // 005b436d
            mem.F32(self + GE.r_mins + 4) = -radius;
            mem.F32(self + GE.r_mins + 8) = 0.0f;                                               // 005b4389
            mem.F32(self + GE.r_maxs) = radius;                                                 // 005b4361
            mem.F32(self + GE.r_maxs + 4) = radius;
            mem.F32(self + GE.r_maxs + 8) = height;                                             // 005b4380
        }
        mem.I32(self + GE.health) = 32000;                                                      // 005b4391
        mem.U8(self + GE.takedamage) = 1;                                                       // 005b439b
        mem.U8(self + GE.handler) = 7;                                                          // 005b43a2
        if (spawnVars)
        {
            // 005b43bd..005b43d3: "wait" present and 0 >= wait (comiss: a NaN wait does not set the flag).
            if (G_SpawnFloat("wait", "", out float wait) && 0.0f >= wait)
                mem.I32(self + GE.spawnflags) |= 0x200;
            if (InitTrigger(self))                                                              // 005b43e3 005b7010
                SV_LinkEntity(self);                                                            // 005b43f0 004090a0
            return;
        }
        mem.I32(self + GE.s_eFlags) |= 1;                                                       // 005b43fb
        mem.U8(self + GE.r_svFlags) = 0x21;                                                     // 005b440a
        mem.I32(self + GE.r_contents) = 0x405c0008;                                             // 005b4411
        if (mem.U16(self + GE.model) == 0)
            mem.I32(self + GE.s_eFlags) |= 0x20;                                                // 005b441d
        SV_LinkEntity(self);                                                                    // 005b4424
    }

    // ===== t6mp 0043ea10: Respond_trigger_damage(ent, mod) (server 005fef10) =====
    // The spawnflags switch means of death off: 1 pistol bullets, 2 rifle bullets, 4 and 8 grenades / projectiles and their
    // splash (3..6; 8 also explosives 15), 0x10 the splashes (4, 6), 0x20 melee, 0x100 unknown and 10..14.
    internal static bool Respond_trigger_damage(int spawnflags, int mod)
    {
        if ((spawnflags & 1) != 0 && mod == 1) return false;
        if ((spawnflags & 2) != 0 && mod == 2) return false;
        if ((spawnflags & 4) != 0 && mod >= 3 && mod <= 6) return false;
        if ((spawnflags & 8) != 0 && mod >= 3 && (mod <= 6 || mod == 0xf)) return false;
        if ((spawnflags & 0x10) != 0 && (mod == 4 || mod == 6)) return false;
        if ((spawnflags & 0x20) != 0 && mod == 7) return false;
        if ((spawnflags & 0x100) != 0 && (mod == 0 || (mod > 9 && mod <= 0xe))) return false;
        return true;
    }

    // ===== t6mp 006dfe90: Activate_trigger_damage(ent, other, damage, mod) (server 005fef90) =====
    internal void Activate_trigger_damage(uint ent, uint other, int damage, int mod)
    {
        int threshold = mem.I32(ent + TD_threshold);
        if (threshold > 0 && damage < threshold)                                                // 006dfea0..006dfea6
            return;
        if (!Respond_trigger_damage(mem.I32(ent + GE.spawnflags), mod))                         // 006dfeaf 0043ea10
            return;
        mem.I32(ent + GE.health) -= damage;                                                     // 006dfebb
        int accumulate = mem.I32(ent + TD_accumulate);
        if (accumulate != 0 && 32000 - mem.I32(ent + GE.health) < accumulate)                   // 006dfecd..006dfeda
            return;
        if (mod != -1)
            G_Trigger(ent, other);                                                              // 006dfee7 0049c9f0
        mem.I32(ent + GE.health) = 32000;                                                       // 006dfef9
        if ((mem.I32(ent + GE.spawnflags) & 0x200) != 0)
            Scripts.ExecEntThreadAndFree(this, mem.I32(ent + GE.s_number), g_scr_data.delete_); // 006dff06 0069eb20
    }

    // ===== t6mp 00575740: Use_trigger_damage(ent, other, activator) (server 005ff030) =====
    // The client image inlines Activate_trigger_damage(ent, other, accumulate + 1, -1): the means of death -1 passes every
    // filter and queues no "trigger" notify.
    void Use_trigger_damage(uint ent)
    {
        int accumulate = mem.I32(ent + TD_accumulate);
        int threshold = mem.I32(ent + TD_threshold);
        int damage = accumulate + 1;
        if (threshold > 0 && damage < threshold)                                                // 00575754..0057575a
            return;
        mem.I32(ent + GE.health) -= damage;                                                     // 0057575c
        if (accumulate != 0 && 32000 - mem.I32(ent + GE.health) < accumulate)                   // 00575768..00575775
            return;
        mem.I32(ent + GE.health) = 32000;                                                       // 00575781
        if ((mem.I32(ent + GE.spawnflags) & 0x200) != 0)
            Scripts.ExecEntThreadAndFree(this, mem.I32(ent + GE.s_number), g_scr_data.delete_); // 0057578e 0069eb20
    }

    readonly SightClip triggerDamageClip_ = new() { Mask = 0xffffffff };

    // ===== t6mp 006e5fc0 / 006a0420: the body G_CheckHitTriggerDamage and G_GrenadeTouchTriggerDamage share =====
    // The trigger_damage entities (classname; contents 0x400000) in the segment's box that the segment crosses
    // (SV_SightTraceCapsuleToEntity 005d3490 with a point clip, mask -1, no pass entity) are notified "damage" (damage,
    // activator, direction, the zero point, the means of death) and activated; a trigger without accumulate goes back to
    // 32000 health. requiredFlags: the grenade variant only takes triggers with flags bit 0x4000.
    internal void TriggerDamageSegment(uint activator, Vector3 start, Vector3 end, int damage, int mod, int requiredFlags)
    {
        Span<float> mins = [MathF.Min(start.X, end.X), MathF.Min(start.Y, end.Y), MathF.Min(start.Z, end.Z)];   // 00438f20
        Span<float> maxs = [MathF.Max(start.X, end.X), MathF.Max(start.Y, end.Y), MathF.Max(start.Z, end.Z)];
        List<int> touch = SV_AreaEntities(mins, maxs, 0x400000);                                // 006e60b8 005ea190
        if (touch.Count == 0)
            return;
        // 006e601c..006e60b2: the direction; a length whose negation is >= 0 (zero) divides by 1.
        Vector3 dir = end - start;
        float length = MathF.Sqrt(dir.Y * dir.Y + dir.X * dir.X + dir.Z * dir.Z);
        if (-length >= 0.0f)
            length = 1.0f;
        float scale = 1.0f / length;
        dir = new Vector3(dir.X * scale, dir.Y * scale, dir.Z * scale);
        SightClip clip = triggerDamageClip_;
        clip.Start[0] = start.X; clip.Start[1] = start.Y; clip.Start[2] = start.Z;
        clip.End[0] = end.X; clip.End[1] = end.Y; clip.End[2] = end.Z;
        ushort triggerDamage = scr_const["trigger_damage"];
        foreach (int number in touch)
        {
            uint ent = T6GameMemory.Ent(number);
            if (mem.U16(ent + GE.classname) != triggerDamage)                                   // 006e6195
                continue;
            if (requiredFlags != 0 && (mem.I32(ent + GE.flags) & requiredFlags) == 0)           // 006a0609
                continue;
            if (SV_SightTraceCapsuleToEntity(clip, mem.I32(ent + GE.s_number)) == 0)            // 006e61ad 005d3490
                continue;
            GscVm.Scr_AddConstString(inst, scr_const[MeansOfDeathConsts[mod]]);                 // 006e61c6 0066b740
            GscVm.Scr_AddVector(inst, [0.0f, 0.0f, 0.0f]);                                      // 006e61d2 0052c450 (vec3_origin)
            GscVm.Scr_AddVector(inst, [dir.X, dir.Y, dir.Z]);                                   // 006e61de
            Scr_AddEntity(activator);                                                           // 006e61e6 006a4790
            GscVm.Scr_AddInt(inst, damage);                                                     // 006e61ee 00523b50
            GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["damage"], 5);   // 006e61fe 00415b40
            Activate_trigger_damage(ent, activator, damage, mod);                               // 006e6207 006dfe90
            if (mem.I32(ent + TD_accumulate) == 0)
                mem.I32(ent + GE.health) = 32000;                                               // 006e6218
        }
    }
}
