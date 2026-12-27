using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G_Damage (t6mp 004bb630) and the damage notifications: the dispatch to a client / actor / vehicle / plain entity, the plain
// entity's health, the "damage" notify, and the entity's pain / die handlers (entityHandlers[handler], the table at t6mp
// 00d4d300); G_DamageClient (00663d10) and the player callbacks Scr_PlayerDamage / Scr_PlayerKilled (the gametype's
// CodeCallback_PlayerDamage / CodeCallback_PlayerKilled).
//
// Actors go through their authored damage callback (GDamageActor.cs); vehicles go to G_DamageVehicle.
// Destructibles and unmounted entity pain/die owners retain their explicit boundaries.
// Ledger: Docs/T6Combat.md.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>entityHandlers[handler].pain (the table at t6mp 00d4d300, stride 0x30, +0x14), one address per handler 0..32.</summary>
    static readonly uint[] EntityPainHandlers =
    [
        0, 0x00620b90, 0x00620b90, 0, 0, 0, 0, 0x005554d0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0x00485e50, 0x00485e50, 0, 0x005d3ea0, 0, 0, 0, 0,
    ];

    /// <summary>entityHandlers[handler].die (+0x1c), one address per handler 0..32.</summary>
    static readonly uint[] EntityDieHandlers =
    [
        0, 0x004c5870, 0x004c5870, 0, 0, 0, 0, 0x0052bd50, 0, 0, 0,
        0, 0, 0x00522850, 0x00522850, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0x0053b190, 0x0053b190, 0, 0x0050d460, 0, 0, 0, 0,
    ];

    static uint EntityPain(byte handler) =>
        handler < EntityPainHandlers.Length ? EntityPainHandlers[handler] : throw Trap(0x00d4d300, $"entityHandlers[{handler}]: no such handler");

    static uint EntityDie(byte handler) =>
        handler < EntityDieHandlers.Length ? EntityDieHandlers[handler] : throw Trap(0x00d4d300, $"entityHandlers[{handler}]: no such handler");

    /// <summary>TEST SEAM (GCombatTests.cs): replaces the entity pain / die handlers; (address, targ, args...) recorded by the test.</summary>
    internal Action<string, uint, uint>? DamageHandlerHook { get; set; }

    /// <summary>g_entities[ENTITYNUM_WORLD (0x3fe)]: the stand-in for a missing inflictor / attacker (t6mp 022b6188).</summary>
    uint WorldEntity => T6GameMemory.Ent(0x3fe);

    // ===== t6mp 004bb630: G_Damage(targ, inflictor, attacker, dir, point, damage, dflags, mod, weapon, hitLoc, modelIndex, partName, timeOffset, boneIndex) =====
    // A client goes to G_DamageClient; a shield hit does nothing else; an actor / vehicle to theirs; a plain entity that takes
    // damage: a missing inflictor / attacker is the world entity, an unset weapon (0xff) the inflictor's weapon, the damage is
    // at least 1 and goes through the destructible (unless dflags 1), the health drops (not for a trigger_damage), the
    // "damage" notify is sent to the script, and the entity's die (health <= 0, clamped to -999, with a "death" notify) or pain
    // handler runs.
    internal void G_Damage(uint targ, uint inflictor, uint attacker, float[]? dir, float[]? point, int damage, int dflags, int mod,
        uint weapon, int hitLoc, uint modelIndex, uint partName, int timeOffset, ushort boneIndex)
    {
        if (mem.U32(targ + GE.client) != 0)
        {
            G_DamageClient(targ, inflictor, attacker, dir, point, damage, dflags, mod, weapon, hitLoc, timeOffset, boneIndex);   // 004bb6a0 00663d10
            return;
        }
        if (hitLoc == HitLocShield)
            return;                                                                             // 004bb6ba
        if (mem.U32(targ + (uint)GL.gentity_t.actor) != 0)
        {
            G_DamageActor(targ, inflictor, attacker, dir, point, damage, dflags, mod, weapon, hitLoc, timeOffset, boneIndex);
            return;
        }
        if (mem.U32(targ + (uint)GL.gentity_t.vehicle) != 0)
        {
            G_DamageVehicle(targ, inflictor, attacker, dir, point, damage, dflags, mod, weapon, hitLoc, timeOffset, modelIndex, partName);   // 004bb78e 004ca930 (GVehicleDamage.cs)
            return;
        }
        if (mem.U8(targ + GE.takedamage) == 0)
            return;                                                                             // 004bb79e
        if (inflictor == 0)
            inflictor = WorldEntity;                                                            // 004bb7b5
        if (attacker == 0)
            attacker = WorldEntity;                                                             // 004bb7cc
        if ((weapon & 0xff) == 0xff)
            weapon = G_GetWeaponForEntity(inflictor);                                           // 004bb7e4 00609c90
        if (dir == null)
            throw Trap(0x004bb82d, "G_Damage: a plain entity damaged without a direction (retail normalises through a NULL pointer)");
        float[] dirNormal = Vec3NormalizeTo(dir);                                               // 004bb82d 006d1f00
        if (damage < 1)
            damage = 1;
        if (DvarBool("g_debugDamage"))
            Com_Printf(0x1a, $"target:{mem.I32(targ + GE.s_number)} health:{mem.I32(targ + GE.health)} damage:{damage}\n");   // 004bb848 00478710
        if (damage != 0 && (dflags & 1) == 0 && mem.U32(targ + (uint)GL.gentity_t.destructible) != 0)
        {
            int transferred = DestructibleDamage(targ, attacker, dir, point ?? throw Trap(0x006a98e0,
                "DestructibleDamage: source direct damage requires a contact point"), damage, mod, modelIndex, partName, weapon);
            // 004bb873..004bb8dd: both branches damage the actual pieces.
            // Flag0x10 discards their transfer result, retaining entity damage.
            if ((dflags & 0x10) == 0) damage = transferred;
        }
        if (mem.U16(targ + GE.classname) != scr_const["trigger_damage"])
            mem.I32(targ + GE.health) -= damage;                                                // 004bb8f0
        string weaponName = T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon);                // 004bb90a 00458190
        G_DamageNotify(scr_const["damage"], targ, attacker, dir, point, damage, mod, dflags, modelIndex, partName, weaponName, 0);   // 004bb947 00463390
        byte handler = mem.U8(targ + GE.handler);
        int health = mem.I32(targ + GE.health);
        if (health <= 0)
        {
            if (health < -999)
                mem.I32(targ + GE.health) = -999;                                               // 004bb960
            Scr_AddEntity(attacker);                                                            // 004bb96d 006a4790
            GscVm.Scr_NotifyNum(inst, mem.I32(targ + GE.s_number), 0, scr_const["death"], 1);   // 004bb97d 00415b40
            uint die = EntityDie(handler);
            if (die != 0)
                CallDieHandler(die, targ, inflictor, attacker, damage, mod, weapon, dirNormal, hitLoc, timeOffset);   // 004bb9c5
            return;
        }
        uint pain = EntityPain(handler);
        if (pain != 0)
            CallPainHandler(pain, targ, attacker, damage, point, mod, dirNormal, hitLoc, weapon);   // 004bba0d
    }

    /// <summary>Vec3NormalizeTo (t6mp 006d1f00): dir / |dir|, a zero length reading as 1.</summary>
    static float[] Vec3NormalizeTo(ReadOnlySpan<float> v)
    {
        float len = MathF.Sqrt(v[1] * v[1] + v[0] * v[0] + v[2] * v[2]);
        if (!(-len < 0.0f))
            len = 1.0f;
        float inv = 1.0f / len;
        return [v[0] * inv, v[1] * inv, v[2] * inv];
    }

    // ===== t6mp 00463390: G_DamageNotify(notify, targ, attacker, dir, point, damage, mod, dFlags, modelIndex, partName, weaponName, inflictor) =====
    // Eleven values to the script: the inflictor (the attacker when none), the damage flags, the weapon name, the hit part (""
    // when none), the hit model and its tag (both "" for no model index, a destructible, or a vehicle whose attachment slot
    // is empty), the means of death, the point, the direction (the world origin when null), the attacker and the damage;
    // Scr_NotifyNum(targ, notify, 11).
    internal void G_DamageNotify(ushort notify, uint targ, uint attacker, float[]? dir, float[]? point, int damage, int mod, int dFlags,
        uint modelIndex, uint partName, string weaponName, uint inflictor)
    {
        Scr_AddEntity(inflictor == 0 ? attacker : inflictor);                                   // 004633a3 006a4790
        GscVm.Scr_AddInt(inst, dFlags);                                                         // 004633af 00523b50
        AddString(weaponName);                                                                  // 004633bb 0048f350
        if (partName != 0)
            GscVm.Scr_AddConstString(inst, partName);                                           // 004633ce 0066b740
        else
            AddString("");                                                                      // 004633dc
        uint tagNames = targ + 0x2d0, modelNames = targ + 0x2aa;
        if (modelIndex == 0 || mem.U32(targ + (uint)GL.gentity_t.destructible) != 0 ||
            (mem.U32(targ + (uint)GL.gentity_t.vehicle) != 0 && mem.U16(tagNames + modelIndex * 2) == 0))
        {
            AddString("");                                                                      // 00463443
            AddString("");
        }
        else
        {
            ushort modelName = sv_configstrings[mem.U16(modelNames + modelIndex * 2) + 0x436]; // 0046340e 0062a470
            GscVm.Scr_AddConstString(inst, mem.U16(tagNames + modelIndex * 2));                 // 00463430
            GscVm.Scr_AddConstString(inst, modelName);                                          // 00463438
        }
        GscVm.Scr_AddConstString(inst, ModConst(mod));                                          // 0046346f
        GscVm.Scr_AddVector(inst, point ?? [0f, 0f, 0f]);                                       // 0046348a 0052c450
        GscVm.Scr_AddVector(inst, dir ?? [0f, 0f, 0f]);                                         // 004634a4
        Scr_AddEntity(attacker);                                                                // 004634af
        GscVm.Scr_AddInt(inst, damage);                                                         // 004634bb
        GscVm.Scr_NotifyNum(inst, mem.I32(targ + GE.s_number), 0, notify, 0xb);                 // 004634c8 00415b40
    }
}
