using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// The damage script methods: dodamage (t6mp 0084a870). The radius damage builtins are in GRadiusDamage.cs.
// ============================================================================

internal sealed partial class T6ServerGame
{
    void RegisterDamageMethods()
    {
        Method(0x0084a870, (g, e) => g.ScriptEnt_DoDamage(e));
    }

    // ===== t6mp 0084a870: dodamage(damage, source [, attacker [, inflictor [, hitLoc [, mod [, flags [, weapon]]]]]]) =====
    // The parameters are read from the highest given one down (a count switch with fall-through): the weapon by full name, the
    // flags, the means of death, the hit location (the index of its lowercased constant name, 0 when unknown; the default
    // without the parameter is HITLOC_HEAD), the inflictor and the attacker entities, the source vector (a non-finite
    // component is the script error "Source Damage vector is invalid") and the damage. The direction is the target's position
    // (a client's player-state origin) minus the source, normalised (none when the length is 0). A target that is a
    // destructible and not a vehicle takes radius damage first, then G_Damage with flag0x10 retaining entity damage after its direct-piece hit.
    void ScriptEnt_DoDamage(scr_entref_t entref)
    {
        uint self = 0, attacker = 0, inflictor = 0;
        float damage = 0f;
        int flags = 0, mod = Mod.Unknown;
        int hitLoc = 2;                                                                         // HITLOC_HEAD
        uint weapon = 0xff;
        Span<float> source = stackalloc float[3];
        uint count = GscVm.Scr_GetNumParam(inst);                                               // 0084a89c 006bc560
        if (count is >= 2 and <= 8)
        {
            if (count >= 8)
                weapon = G_GetWeaponForFullName(S(GscVm.Scr_GetString(inst, 7)));               // 0084a8bb 0054e990 -> 006f80f0
            if (count >= 7)
                flags = GscVm.Scr_GetInt(inst, 6);                                              // 0084a8cf
            if (count >= 6)
                mod = G_MeansOfDeathFromScriptParam(5);                                         // 0084a8db 0059dd70
            if (count >= 5)
            {
                uint name = GscVm.Scr_GetConstLowercaseString(inst, 4);                         // 0084a8eb 005224b0
                hitLoc = 0;
                for (int i = 0; i < HitLocCount; ++i)
                {
                    if (hitLocConstNames_[i] == (ushort)name)
                    {
                        hitLoc = i;
                        break;
                    }
                }
            }
            if (count >= 4)
                inflictor = SpawnScrGetEntity(3);                                               // 0084a8ff 00443170
            if (count >= 3)
                attacker = SpawnScrGetEntity(2);                                                // 0084a90d
            GscVm.Scr_GetVector(inst, 1, source);                                               // 0084a920 006be970
            damage = (float)GscVm.Scr_GetFloat(inst, 0);                                        // 0084a929 00581e50
            self = EntityOfEntref(entref);                                                      // 0084a93c 0057df30
            if (IsNonFinite(source[0]) || IsNonFinite(source[1]) || IsNonFinite(source[2]))
                GscVm.Scr_Error(inst, GscFormat.va("Source Damage vector is invalid : %f %f %f", (double)source[0], (double)source[1], (double)source[2]), false);   // 0084a9c5 00539660
        }
        else
        {
            // the switch's default (fewer than 2 or more than 8 parameters): the locals as initialised, no entity: retail
            // dereferences NULL here.
            throw Trap(0x0084a8aa, $"dodamage with {count} parameters (retail reads through a NULL entity)");
        }
        uint client = mem.U32(self + GE.client);
        Span<float> position = client != 0
            ? [mem.F32(client + GL.playerState_s.origin), mem.F32(client + GL.playerState_s.origin + 4), mem.F32(client + GL.playerState_s.origin + 8)]
            : [mem.F32(self + GE.r_currentOrigin), mem.F32(self + GE.r_currentOrigin + 4), mem.F32(self + GE.r_currentOrigin + 8)];
        float dx = position[0] - source[0], dy = position[1] - source[1], dz = position[2] - source[2];
        float length = MathF.Sqrt(dy * dy + dx * dx + dz * dz);                                 // 0084aa69
        float divisor = !(-length < 0.0f) ? 1.0f : length;
        float inv = 1.0f / divisor;
        float[]? dir = length != 0.0f ? [dx * inv, dy * inv, dz * inv] : null;                  // 0084aab2: a zero length is no direction
        if (mem.U32(self + (uint)GL.gentity_t.vehicle) == 0 && mem.U32(self + (uint)GL.gentity_t.destructible) != 0)
        {
            DestructibleRadiusDamage(self, source, damage, 10f, 400f, mod, attacker, weapon); // 0084ab1b: return discarded
            flags |= 0x10;                                                                 // 0084ab25
        }
        G_Damage(self, inflictor, attacker, dir, [source[0], source[1], source[2]], (int)damage, flags, mod, weapon, hitLoc, 0, 0, 0, 0);   // 0084ab54 004bb630
    }

}
