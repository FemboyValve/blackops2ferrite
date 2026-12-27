using System.Numerics;
using T6.Content.Gsc;

namespace T6.Game;

// g_weapon.cpp FireWeaponMelee / Weapon_Melee / Weapon_Melee_NotifyClient;
// source_part85.cpp Melee_Trace; source_part135.cpp Weapon_Melee_internal.
// Recovered server addresses are provenance, not an assertion of client-image differential parity.
internal sealed partial class T6ServerGame
{
    // CoDMPServer_s_PC.exe 00b1c4c8, nine vec2_t entries read directly from the PE image.
    static readonly Vector2[] MeleeTraceOffsets =
    [new(0, 0), new(.5f, 0), new(-.5f, 0), new(0, .5f), new(0, -.5f),
     new(1, 1), new(-1, 1), new(1, -1), new(-1, -1)];

    internal void FireWeaponMelee(uint ent, int gameTime)
    {
        uint client = mem.U32(ent + GE.client);
        T6PlayerState ps = LoadPlayerState(ent);
        if ((ps.EFlags & 0x300) != 0 && mem.U8(ent + (uint)GL.gentity_t.active) != 0)
            return;
        uint held = mem.U32(ent + (uint)GL.entityState_s.weapon);
        uint weapon = T6BgWeaponsPs.IsUseAsMeleeWeapon(WeaponDefs, held) ? held : ps.MeleeWeaponData;
        var wp = new T6WeaponParms { Weapon = weapon, Variant = WeaponDefs.Variant(weapon), Def = WeaponDefs.Def(weapon),
            MuzzleTrace = G_GetPlayerViewOrigin(client) };
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
        GscVm.Scr_NotifyNum(inst, mem.I32(ent + GE.s_number), 0, scr_const["weapon_melee"], 1);
        T6View.AngleVectors(new(ps.ViewanglesPitch, ps.ViewanglesYaw, mem.F32(client + GL.playerState_s.viewangles + 8)), out wp.Forward, out wp.Right, out wp.Up);
        bool zombiePerk = (SessionModeStateForPmove & 0x10) != 0 && BG_HasPerk(ps, 0x2a);
        float range = DvarFloatOrZero(zombiePerk ? "player_zombieMeleeRange" : wp.Def.bHasBayonet ? "player_bayonetRange" : "player_meleeRange");
        float width = DvarFloatOrZero(zombiePerk ? "player_zombieMeleeWidth" : "player_meleeWidth");
        float height = DvarFloatOrZero(zombiePerk ? "player_zombieMeleeHeight" : "player_meleeHeight");
        Weapon_Melee(ent, wp, range, width, height, gameTime);
    }

    // ===== Weapon_Melee (server 0062a320, t6zm 006d9620)(ent, wp, range, width, height, gameTime) =====
    // The client rewind, actors_rewind_context_t::rewind, the melee (returning the hit entity), the context restore,
    // the client restore.
    internal uint Weapon_Melee(uint ent, T6WeaponParms wp, float range, float width, float height, int gameTime)
    {
        var antilagClients = new AntilagClientStore();
        G_AntiLagRewindClientPos(gameTime, antilagClients);                                     // t6mp 005f52d0, t6zm 006d9635 00668030
        try
        {
            var actorRewind = new ActorRewindContext();
            try
            {
                Actor_RewindContextRewind(actorRewind, level_time, gameTime);                  // t6zm 006d9659 005fbf70
                return Weapon_Melee_internal(ent, wp, range, width, height);                    // t6zm 006d969c 008692a0
            }
            finally { Actor_RewindContextRestore(actorRewind); }                               // t6zm 006d96ad 0049f7b0
        }
        finally { G_AntiLag_RestoreClientPos(antilagClients); }                                // t6zm 006d96b7 00651270
    }

    internal bool Melee_Trace(uint ent, T6WeaponParms wp, int damage, float range, float width, float height,
        out T6Trace result, out Vector3 hit)
    {
        result = T6Trace.Clear;
        hit = default;
        // Retail client attacks start ten units behind the muzzle (server 00ad1924 = 10.0f).
        Vector3 start = wp.MuzzleTrace;
        if (mem.U32(ent + GE.client) != 0)
            start -= wp.Forward * 10f;
        int count = !(width <= 0f) || !(height <= 0f) ? 9 : 1;
        for (int i = 0; i < count; ++i)
        {
            Vector3 end = new(wp.Forward.X * range + wp.MuzzleTrace.X,
                wp.Forward.Y * range + wp.MuzzleTrace.Y, wp.Forward.Z * range + wp.MuzzleTrace.Z);
            if (count > 1)
            {
                float x = MeleeTraceOffsets[i].X * width, y = MeleeTraceOffsets[i].Y * height;
                end = new(wp.Up.X * y + (wp.Right.X * x + end.X), wp.Up.Y * y + (wp.Right.Y * x + end.Y),
                    wp.Up.Z * y + (wp.Right.Z * x + end.Z));
            }
            T6Trace trace = G_LocationalTrace(start, end, mem.I32(ent + GE.s_number), 0x280e893, priorityMap: true);
            Vector3 point = new((end.X - start.X) * trace.Fraction + start.X,
                (end.Y - start.Y) * trace.Fraction + start.Y, (end.Z - start.Z) * trace.Fraction + start.Z);
            if (i == 0)
                G_CheckHitTriggerDamage(ent, wp.MuzzleTrace, point, damage, 7);
            if (trace.Fraction == 1f || (trace.Sflags & 0x10) != 0)
                continue;
            uint victim = T6GameMemory.Ent(TraceEntityHitId(trace));
            if (mem.U32(ent + GE.client) != 0 && mem.U32(victim + (uint)GL.gentity_t.sentient) != 0)
            {
                result = trace; hit = point; return true;
            }
            if (!(trace.Fraction > result.Fraction))
            { result = trace; hit = point; }
        }
        return result.Fraction < 1f;
    }

    internal uint Weapon_Melee_internal(uint ent, T6WeaponParms wp, float range, float width, float height)
    {
        int damage = wp.Def.iMeleeDamage;
        if (mem.U32(ent + (uint)GL.gentity_t.actor) != 0)
            damage = Dvar("ai_meleeDamage") is null ? 0 : DvarInt("ai_meleeDamage");
        if (!Melee_Trace(ent, wp, damage, range, width, height, out T6Trace trace, out Vector3 point))
            return 0;
        if (trace.HitType == T6TraceHitType.Glass)
        {
            // 0086a5ef..0086a627: GlassSv_Damage(hitId, 5 (c8b448), bayonet (weapon def +0x64e, 0065f1c0) ? 8 : 7, the hit
            // point, the weapon forward), and nothing is hit.
            bool bayonetGlass = WeaponDefs.Def(mem.U32(ent + GL.entityState_s.weapon)).bHasBayonet;
            GlassSv_Damage((ushort)trace.HitId, 5, bayonetGlass ? 8 : 7, point, wp.Forward);   // 0086a622 00453980
            return 0;
        }
        uint victim = T6GameMemory.Ent(TraceEntityHitId(trace));
        bool shield = trace.PartGroup == HitLocShield;
        uint client = mem.U32(ent + GE.client), victimClient = mem.U32(victim + GE.client);
        bool gunModel = wp.Def.gunXModel != 0 && Database.Memory.U32(wp.Def.gunXModel) != 0;
        int hitKind = gunModel ? 1 : wp.Def.bHasBayonet ? 2 : mem.U32(ent + (uint)GL.gentity_t.actor) != 0 ? 3 : 0;
        if (victimClient != 0 && !string.IsNullOrEmpty(wp.Def.meleeImpactRumble))
        {
            mem.U8(victim + GL.gentity_t.r + GL.entityShared_t.svFlags) &= 0xfe;
            G_AddEvent(victim, 0x70, G_RumbleIndex(wp.Def.meleeImpactRumble!));
        }
        bool blood = client != 0 && victimClient != 0 && !shield &&
            (!OnSameTeam(ent, victim) || DvarInt("scr_hardcore") != 0);
        if (blood)
            G_AddEvent(ent, 0x37, hitKind);
        // This routine uses a modulo, unlike the scaled G_irand helper.
        animHoldrand_ = unchecked(animHoldrand_ * 0x343fdu + 0x269ec3u);
        int totalDamage = damage + (int)((animHoldrand_ >> 17) % 5);
        Vector3 direction = new(wp.Forward.X, wp.Forward.Y, wp.Forward.Z + 1f);
        if (client != 0 && victimClient != 0)
            Scr_PlayerMelee(ent, victim, totalDamage, wp.Weapon, point, direction, trace.BoneIndex, shield);
        else
            Weapon_Melee_NotifyClient(ent, victim, mem.U32(victim + (uint)GL.gentity_t.actor) != 0 ? 0x35 : 0x36,
                wp, point, trace.BoneIndex, shield);
        if (mem.I32(victim + GE.s_number) == 0x3fe || mem.U8(victim + GE.takedamage) == 0)
            return 0;
        if (shield)
        {
            G_ShieldNotifyAndDamage(victim, ent, ent, [direction.X, direction.Y, direction.Z], [point.X, point.Y, point.Z], totalDamage,
                0, 7, wp.Def.weapType == T6WeapType.WEAPTYPE_RIOTSHIELD ? wp.Weapon : 0, 0);
            return victim;
        }
        bool bayonet = WeaponDefs.Def(mem.U32(ent + GL.entityState_s.weapon)).bHasBayonet;
        G_Damage(victim, ent, ent, [direction.X, direction.Y, direction.Z], [point.X, point.Y, point.Z], totalDamage,
            0, bayonet ? 8 : 7, 0xff, trace.PartGroup, trace.ModelIndex, trace.PartName, 0, 0);
        return victim;
    }

    void Scr_PlayerMelee(uint attacker, uint victim, int damage, uint weapon, Vector3 point, Vector3 direction, ushort bone, bool shield)
    {
        GscVm.Scr_AddInt(inst, shield ? 1 : 0);
        GscVm.Scr_AddInt(inst, bone);
        AddVectorOrUndefined([direction.X, direction.Y, direction.Z]);
        AddVectorOrUndefined([point.X, point.Y, point.Z]);
        AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
        GscVm.Scr_AddInt(inst, damage);
        Scr_AddEntity(attacker);
        Scripts.ExecEntThreadAndFree(this, mem.I32(victim + GE.s_number), g_scr_data.gametype_playermelee, 7);
    }

    void Weapon_Melee_NotifyClient(uint attacker, uint victim, int eventType, T6WeaponParms wp, Vector3 point, ushort bone, bool shield)
    {
        uint temp = G_TempEntity([point.X, point.Y, point.Z], eventType);
        mem.I16(temp + GL.entityState_s.otherEntityNum) = (short)mem.I32(victim + GE.s_number);
        int flags = wp.Def.gunXModel != 0 && Database.Memory.U32(wp.Def.gunXModel) != 0 && mem.U32(attacker + GE.client) != 0 ? 1 : 0;
        uint weapon = mem.U32(attacker + GL.entityState_s.weapon);
        bool melee = mem.U16(attacker + GE.s_eType) == 1 && !T6BgWeaponsPs.IsUseAsMeleeWeapon(WeaponDefs, weapon);
        mem.U32(temp + GL.entityState_s.weapon) = melee ? LoadPlayerState(attacker).MeleeWeaponData : weapon;
        mem.U8(temp + GL.entityState_s.weaponModel) = melee ? BG_GetPlayerWeaponModel(mem.U32(attacker + GE.client), LoadPlayerState(attacker).MeleeWeaponData)
            : mem.U8(attacker + GL.entityState_s.weaponModel);
        if (shield) flags |= 2;
        if (mem.U32(attacker + (uint)GL.gentity_t.actor) != 0)
        { flags |= 4; mem.U8(temp + GL.entityState_s.un1) = (byte)bone; }
        mem.I32(temp + GL.entityState_s.eventParm) |= flags;
    }
}
