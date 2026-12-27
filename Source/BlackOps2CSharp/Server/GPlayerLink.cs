using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// Player builtins beyond the playerState readers (GPlayerBuiltins.cs): linking a player to an entity (playerlinkto,
// playerlinktodelta and the linked-view switches), taking a vehicle's player control, the fake fire and the melee hit event, the
// spectate / tactical insertion permissions, the host test, and the other per-player settings. t6mp handlers, addresses in the banners.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>A member of the player's link state in t6mp (the server's gclient_t offset less 0x10): link_useTagAnglesForViewAngles
    /// (0x56fa), link_useBaseAnglesForViewClamp (0x56fb), linkAnglesFrac (0x56fc), prevLinkAnglesSet (0x56f8), link_viewClamp (0x5700).</summary>
    static uint LinkMember(uint client, int serverOffset) => client + (uint)GC.AfterSess(serverOffset);

    /// <summary>The link_viewClamp goals the arc parameters of playerlinkto fill (client + 0x5700 + these): minimum goals at +0x10 / +0x14,
    /// maximum goals at +0x28 / +0x2c (ClientSpawn's reset to -180 / 180 writes the same members).</summary>
    const uint ViewClampMinGoal0 = 0x10, ViewClampMinGoal1 = 0x14, ViewClampMaxGoal0 = 0x28, ViewClampMaxGoal1 = 0x2c;

    /// <summary>gentity_t.flags bits: FL_LINKED-like 0x1000 (islinkedto 00849465 tests it) and the "mantle blocking" bit 0x80000000
    /// of a link target (playerlinkto 00843979 clears the player's mantle flag for it); tactical insertion off 0x400 (00849500).</summary>
    const uint EntityFlagLinkedChild = 0x1000, EntityFlagBlocksMantle = 0x80000000, EntityFlagNoTacticalInsertion = 0x400;

    /// <summary>The link target's tag retail treats as "none": the empty string stored in the scr_const member named "_" (t6mp 024e5588).</summary>
    uint EmptyScrConst => scr_const["_"];

    void RegisterPlayerLinkBuiltins()
    {
        RegisterEntityLinkBuiltins();
        Method(0x008439d0, (g, e) => g.ScriptEnt_PlayerLinkTo(e, PlayerLinkMode.Plain));
        Method(0x008439f0, (g, e) => g.ScriptEnt_PlayerLinkTo(e, PlayerLinkMode.Delta));
        Method(0x00843a10, (g, e) => g.ScriptEnt_PlayerLinkTo(e, PlayerLinkMode.WeaponViewDelta));   // playerlinkweaponviewtodelta
        Method(0x008445f0, (g, e) => g.ScriptEnt_PlayerLinkedOffsetEnable(e));
        Method(0x008446f0, (g, e) => g.ScriptEnt_PlayerLinkedSetUseBaseAngleForViewClamp(e));
        Method(0x006f0da0, (g, e) => g.ScriptEnt_TakePlayerControl(e));
        Method(0x0084ac50, (g, e) => g.ScriptEnt_FakeFire(e));
        Method(0x00825040, (g, e) => g.ScriptEnt_FinishMeleeHit(e));
        Method(0x00849420, (g, e) => g.ScriptEnt_IsLinkedTo(e));
    }

    /// <summary>The third argument of the shared playerlinkto handler (t6mp 008435e0): 0 playerlinkto, 1 playerlinktodelta (2 is
    /// playerlinkweaponviewtodelta, which has its own thunk).</summary>
    enum PlayerLinkMode { Plain = 0, Delta = 1, WeaponViewDelta = 2 }

    // ===== t6mp 008435e0: playerlinkto / playerlinktodelta (entity, [tag, viewFrac, rightArc, leftArc, topArc, bottomArc, useTagAngles]) =====
    // The entity prologue ("not an entity"), parameter 0 an entity ("not an entity" on the parameter), the entity a player ("not a
    // player entity"); the tag (a lowercase constant string, empty means none). linkFlags: delta sets 8 and clears 4, plain clears both.
    // link_useTagAnglesForViewAngles = parameter 7; link_useBaseAnglesForViewClamp 0; linkAnglesFrac = parameter 2 (0); the view clamp
    // goals the four arcs (parameters 3..6, each clamped to 0..1, default 1; the min goals negated) copied to the current / start values
    // (6b6bf0); linkFlags bit 0 and the previous-angles flag cleared; freezecontrols released; a target that blocks mantling clears the
    // player's mantle flag; then G_EntLinkTo (00602460) links and G_InitPlayerLinkAngles (005639d0, t6zm 0053d890) sets up the view, else "failed to link entity".
    void ScriptEnt_PlayerLinkTo(scr_entref_t entref, PlayerLinkMode mode)
    {
        uint ent = EntityOfEntref(entref);
        if (GscVm.Scr_GetType(inst, 0) != VarPointer || GscVm.Scr_GetPointerType(inst, 0) != VarEntity)
            GscVm.Scr_ParamError(inst, 0, "not an entity");
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            GscVm.Scr_ObjectError(inst, "not a player entity");
        uint target = Scr_GetEntity(0);
        uint paramCount = GscVm.Scr_GetNumParam(inst);
        uint tag = 0;
        if (paramCount > 1 && GscVm.Scr_GetType(inst, 1) != 0)
        {
            tag = GscVm.Scr_GetConstLowercaseString(inst, 1);
            if (tag == EmptyScrConst)
                tag = 0;
        }
        uint linkFlags = client + GL.playerState_s.linkFlags;
        if (mode == PlayerLinkMode.Delta)
            mem.U32(linkFlags) = (mem.U32(linkFlags) & ~LinkFlagWeaponViewDelta) | LinkFlagDelta;
        else if (mode == PlayerLinkMode.WeaponViewDelta)
        {
            // 008436ea..00843771 (playerlinkweaponviewtodelta): only the tag "tag_player"; linkFlags gets 4 and loses 8; the
            // word at ps + 0x474 is the target's entity number; then the target is shown to this player: its whole clientMask
            // word in a game mode with bit 2 that is not online (005b44c0(2), 0043e970), else just this client's bit.
            if (tag != scr_const["tag_player"])
                GscVm.Scr_Error(inst, "This function only supports linking to tags named 'tag_player'.", false);   // 00843709
            mem.U32(linkFlags) = (mem.U32(linkFlags) & ~LinkFlagDelta) | LinkFlagWeaponViewDelta;   // 00843711
            mem.U16(client + 0x474) = mem.U16(target);                                          // 00843729
            uint mask = target + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask);
            if (GameModeBit(2) && !SessionIsOnline())
                mem.U32(mask) = 0;                                                              // 00843745
            else
            {
                int clientNum = mem.I32(client + GL.playerState_s.clientNum);
                mem.U32(mask + (uint)((clientNum >> 5) * 4)) &= ~(1u << (clientNum & 0x1f));    // 00843751..0084376f
            }
        }
        else
            mem.U32(linkFlags) &= ~(LinkFlagWeaponViewDelta | LinkFlagDelta);
        mem.U8(LinkMember(client, GL.gclient_t.link_useTagAnglesForViewAngles)) = (byte)(paramCount > 7 && GscVm.Scr_GetInt(inst, 7) != 0 ? 1 : 0);
        mem.U8(LinkMember(client, GL.gclient_t.link_useBaseAnglesForViewClamp)) = 0;
        float frac = paramCount > 2 ? (float)GscVm.Scr_GetFloat(inst, 2) : 0.0f;
        SetClientFlag(client, ClientFlags.FreezeControls, false);
        mem.F32(LinkMember(client, GL.gclient_t.linkAnglesFrac)) = frac;
        uint clamp = LinkMember(client, GL.gclient_t.link_viewClamp);
        mem.F32(clamp + ViewClampMinGoal1) = -LinkArcFraction(paramCount, 3);
        mem.F32(clamp + ViewClampMaxGoal1) = LinkArcFraction(paramCount, 4);
        mem.F32(clamp + ViewClampMinGoal0) = -LinkArcFraction(paramCount, 5);
        mem.F32(clamp + ViewClampMaxGoal0) = LinkArcFraction(paramCount, 6);
        LinkViewClampSnapToGoals(clamp);
        mem.U32(linkFlags) &= ~LinkFlagLinkedViewActive;
        mem.U8(LinkMember(client, GL.gclient_t.prevLinkAnglesSet)) = 0;
        if ((mem.U32(target + GE.flags) & EntityFlagBlocksMantle) != 0)
            mem.U32(client + GL.playerState_s.pm_flags) &= ~T6PmFlags.Mantle;
        if (!G_EntLinkTo(ent, target, (ushort)tag))
            GscVm.Scr_Error(inst, "failed to link entity", false);
        G_InitPlayerLinkAngles(ent);                                                            // t6zm 0053d890 (GPlayerFixedLink.cs)
    }

    /// <summary>ps.linkFlags bits: bit 0 (cleared by playerlinkto, 00843968), the delta link (8) and the weapon-view delta link (4) the
    /// two forms set; the offset-enable bit is <see cref="PlayerScriptBits.LinkFlagOffsetEnable"/>.</summary>
    const uint LinkFlagLinkedViewActive = 0x1, LinkFlagDelta = 0x8, LinkFlagWeaponViewDelta = PlayerScriptBits.LinkFlagWeaponViewDelta;

    // One arc parameter: its value (default 1.0 when absent) clamped to 0..1 as the compiled min/max pair does (00843818..00843837).
    float LinkArcFraction(uint paramCount, uint index)
    {
        float x = paramCount > index ? (float)GscVm.Scr_GetFloat(inst, index) : 1.0f;
        float upper = x - 1.0f < 0.0f ? x : 1.0f;
        return -x < 0.0f ? upper : 0.0f;
    }

    // ===== t6mp 006b6bf0: the view clamp's current and start values take the goals, the times are zeroed =====
    void LinkViewClampSnapToGoals(uint clamp)
    {
        mem.F32(clamp + 0x08) = mem.F32(clamp + ViewClampMinGoal0); mem.F32(clamp + 0x0c) = mem.F32(clamp + ViewClampMinGoal1);
        mem.F32(clamp + 0x20) = mem.F32(clamp + ViewClampMaxGoal0); mem.F32(clamp + 0x24) = mem.F32(clamp + ViewClampMaxGoal1);
        mem.F32(clamp + 0x00) = mem.F32(clamp + ViewClampMinGoal0); mem.F32(clamp + 0x04) = mem.F32(clamp + ViewClampMinGoal1);
        mem.F32(clamp + 0x18) = mem.F32(clamp + ViewClampMaxGoal0); mem.F32(clamp + 0x1c) = mem.F32(clamp + ViewClampMaxGoal1);
        mem.F32(clamp + 0x30) = 0.0f; mem.F32(clamp + 0x34) = 0.0f; mem.F32(clamp + 0x38) = 0.0f;
    }

    // ===== t6mp 008445f0: playerlinkedoffsetenable() =====
    // "Player is not linked." without a tag link (gentity.tagInfo); ps.linkFlags bit 1.
    void ScriptEnt_PlayerLinkedOffsetEnable(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (mem.U32(ent + GL.gentity_t.tagInfo) == 0)
            GscVm.Scr_Error(inst, "Player is not linked.", false);
        mem.U32(mem.U32(ent + GE.client) + GL.playerState_s.linkFlags) |= PlayerScriptBits.LinkFlagOffsetEnable;
    }

    // ===== t6mp 008446f0: playerlinkedsetusebaseangleforviewclamp(bool) =====
    // "Player is not linked." / "Player must be linked using PlayerLinkWeaponViewToDelta()"; link_useBaseAnglesForViewClamp.
    void ScriptEnt_PlayerLinkedSetUseBaseAngleForViewClamp(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        uint client = mem.U32(ent + GE.client);
        if (mem.U32(ent + GL.gentity_t.tagInfo) == 0)
            GscVm.Scr_Error(inst, "Player is not linked.", false);
        if ((mem.U32(client + GL.playerState_s.linkFlags) & PlayerScriptBits.LinkFlagWeaponViewDelta) == 0)
            GscVm.Scr_Error(inst, "Player must be linked using PlayerLinkWeaponViewToDelta()", false);
        mem.U8(LinkMember(client, GL.gclient_t.link_useBaseAnglesForViewClamp)) = (byte)(GscVm.Scr_GetInt(inst, 0) != 0 ? 1 : 0);
    }

    // ===== t6mp 00868f80: the vehicle entity of an entity number =====
    // Its classname must be script_vehicle ("entity %i is not a script_vehicle\n") and it must have a vehicle
    // ("entity %i doesn't have a script_vehicle\n").
    uint GetScriptVehicleEntity(int entnum)
    {
        uint ent = T6GameMemory.Ent(entnum);
        if (mem.U16(ent + GE.classname) != scr_const["script_vehicle"])
            GscVm.Scr_Error(inst, $"entity {entnum} is not a script_vehicle\n", false);
        if (mem.U32(ent + GL.gentity_t.vehicle) == 0)
            GscVm.Scr_Error(inst, $"entity {entnum} doesn't have a script_vehicle\n", false);
        return ent;
    }

    // ===== t6mp 00558d70: the method's script_vehicle entity =====
    // A class other than 0 is the object error "not an entity"; else GetScriptVehicleEntity.
    uint ScriptVehicleOfEntref(scr_entref_t entref)
    {
        if (entref.classnum != 0)
        {
            GscVm.Scr_ObjectError(inst, "not an entity");
            return 0;
        }
        return GetScriptVehicleEntity(entref.entnum);
    }

    // ===== t6mp 006f0da0: takeplayercontrol() =====
    // On a script_vehicle: the vehicle's owner (r.ownerNum - 1 is the owning client's entity) no longer rides it
    // (ps.vehicleState.entity = none).
    void ScriptEnt_TakePlayerControl(scr_entref_t entref)
    {
        uint vehicle = ScriptVehicleOfEntref(entref);
        int owner = mem.U16(vehicle + GE.r_ownerNum);
        if (owner == 0)
            return;
        uint ownerClient = mem.U32(T6GameMemory.Ent(owner - 1) + GE.client);
        mem.I32(ownerClient + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) = T6GameMemory.ENTITYNUM_NONE;
    }

    // ===== t6mp 0084ac50: fakefire(owner, origin, weapon, flag) =====
    // The owner a player ("Owner entity is not a player"), the weapon a valid one ("Invalid weapon name [%s]"). The entity gets the
    // fake-fire eFlag; a player entity sends EV_FAKE_FIRE as a temp entity at the origin (eventParm = the weapon), any other entity as
    // an event of its own (parameter = the weapon); the event's other entity is the owner and its un1 byte the last parameter.
    const int EventFakeFire = 0x55;

    void ScriptEnt_FakeFire(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint owner = Scr_GetEntity(0);
        if (mem.U32(owner + GE.client) == 0)
            GscVm.Scr_ParamError(inst, 0, "Owner entity is not a player");
        Span<float> origin = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 1, origin);
        string name = ParamString(2);
        uint weapon = G_GetWeaponForFullName(name);
        if (weapon == 0 || (weapon & 0xff) == 0)
            GscVm.Scr_ParamError(inst, 2, name.Length != 0 ? $"Invalid weapon name {name}" : "Invalid weapon name");
        mem.U32(ent + GE.s_lerp + GL.LerpEntityState.eFlags) |= EntityScriptBits.EFlagsFakeFire;
        uint reported = ent;
        if (mem.U16(ent + GE.s_eType) == EntityTypePlayer)
        {
            reported = G_TempEntity(origin, EventFakeFire);
            mem.U32(reported + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)) = weapon;
        }
        else
            G_AddEvent(ent, EventFakeFire, (int)weapon);
        mem.U16(reported + (uint)(GL.gentity_t.s + GL.entityState_s.otherEntityNum)) = mem.U16(owner + GE.s_number);
        mem.U8(reported + (uint)(GL.gentity_t.s + GL.entityState_s.un1)) = (byte)GscVm.Scr_GetInt(inst, 3);
    }

    /// <summary>ET_PLAYER (entityState.eType 1).</summary>
    const int EntityTypePlayer = 1;

    // ===== t6mp 00825040: finishmeleehit(attacker, weapon, origin, direction, p4, flag5, flag6) =====
    // A player whose Pmove has run (g_pmove[n].ps is set by ClientThink_real): the attacker is parameter 0 when it is an entity, else
    // the world entity; the weapon a registered one (no error for an unknown); the melee event is EV_MELEE_HIT 0x35 for a set flag 5
    // or 6, else 0x36 (0x35/0x36 are the melee impact events).
    const int EventMeleeHit = 0x35, EventMeleeMiss = 0x36;

    void ScriptEnt_FinishMeleeHit(scr_entref_t entref)
    {
        uint self = PlayerOfEntref(entref);
        int clientNum = mem.I32(mem.U32(self + GE.client) + GL.playerState_s.clientNum);
        if (g_pmove[clientNum].Gjk is null)
            return;
        uint attacker = T6GameMemory.Ent(T6GameMemory.ENTITYNUM_WORLD);
        if (GscVm.Scr_GetType(inst, 0) == VarPointer && GscVm.Scr_GetPointerType(inst, 0) == VarEntity)
            attacker = Scr_GetEntity(0);
        uint weapon = G_GetWeaponForFullName(ParamString(1));
        Span<float> origin = stackalloc float[3];
        Span<float> direction = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 2, origin);
        GscVm.Scr_GetVector(inst, 3, direction);
        ushort parameter4 = (ushort)GscVm.Scr_GetInt(inst, 4);
        bool flag5 = GscVm.Scr_GetInt(inst, 5) != 0;
        bool flag6 = GscVm.Scr_GetInt(inst, 6) != 0;
        G_MeleeHitEvent(attacker, self, flag6 || flag5 ? EventMeleeHit : EventMeleeMiss, weapon, origin, parameter4, flag5);
    }

    // ===== t6mp 006cf160: G_MeleeHitEvent(attacker, victim, event, weapon, origin, direction, parameter4, flag5) =====
    // A temp entity of the event at the origin; its other entity is the victim; eventParm bit 0 when the weapon has a first-person gun
    // model and the attacker is a client, bit 1 for flag 5, bit 2 (with the attacker's actor byte) for an AI attacker. A player attacker
    // not holding a use-as-melee weapon reports his alternate weapon (entityState + 0x6c / +0x71), anyone else his current one.
    void G_MeleeHitEvent(uint attacker, uint victim, int ev, uint weapon, ReadOnlySpan<float> origin, ushort parameter4, bool flag5)
    {
        uint temp = G_TempEntity(origin, ev);
        uint state = temp + (uint)GL.gentity_t.s;
        uint attackerState = attacker + (uint)GL.gentity_t.s;
        mem.U16(state + GL.entityState_s.otherEntityNum) = mem.U16(victim + GE.s_number);
        if (WeaponDefs.HasGunModel(weapon, 0) && mem.U32(attacker + GE.client) != 0)
            mem.U32(state + GL.entityState_s.eventParm) |= 1;
        if (mem.U16(attacker + GE.s_eType) == EntityTypePlayer && !T6BgWeaponsPs.IsUseAsMeleeWeapon(WeaponDefs, mem.U32(attackerState + GL.entityState_s.weapon)))
        {
            mem.U32(state + GL.entityState_s.weapon) = mem.U32(attacker + AttackerAlternateWeapon);
            mem.U8(state + GL.entityState_s.weaponModel) = mem.U8(attacker + AttackerAlternateWeaponModel);
        }
        else
        {
            mem.U32(state + GL.entityState_s.weapon) = mem.U32(attackerState + GL.entityState_s.weapon);
            mem.U8(state + GL.entityState_s.weaponModel) = mem.U8(attackerState + GL.entityState_s.weaponModel);
        }
        if (flag5)
            mem.U32(state + GL.entityState_s.eventParm) |= 2;
        if (mem.U32(attacker + GL.gentity_t.actor) != 0)
        {
            mem.U32(state + GL.entityState_s.eventParm) |= 4;
            mem.U8(state + GL.entityState_s.un1) = (byte)parameter4;
        }
    }

    /// <summary>A player entity's alternate-weapon report in its entity state (lerp.u + 0x18 and the byte after it; 006cf1cc..006cf1d8).</summary>
    const uint AttackerAlternateWeapon = 0x6c, AttackerAlternateWeaponModel = 0x71;

    // ===== t6mp 00849420: islinkedto(entity) =====
    // The entity must be linked to something (gentity.flags 0x1000) and its tag link's parent (tagInfo's first member) be the argument.
    void ScriptEnt_IsLinkedTo(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        if (GscVm.Scr_GetType(inst, 0) != VarPointer || GscVm.Scr_GetPointerType(inst, 0) != VarEntity)
            GscVm.Scr_ParamError(inst, 0, "not an entity");
        if ((mem.U32(ent + GE.flags) & EntityFlagLinkedChild) == 0)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        uint parent = Scr_GetEntity(0);
        uint tagInfo = mem.U32(ent + GL.gentity_t.tagInfo);
        GscVm.Scr_AddInt(inst, tagInfo != 0 && mem.U32(tagInfo) == parent ? 1 : 0);
    }

    // ---- the other per-player settings ----

    void RegisterPlayerSettings()
    {
        // 00823fb0 allowattack(bool): a bot's virtual attack button allowed (bit 1 of its button word set) or not (cleared).
        Method(0x00823fb0, (g, e) =>
        {
            uint record = g.BotRecordOfEntref(e, "AllowAttack");
            if (record == 0)
                return;
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U16(record + BotRecordButtons) |= BotButtonAllowAttack;
            else
                g.mem.U16(record + BotRecordButtons) &= unchecked((ushort)~BotButtonAllowAttack);
        });
        Method(0x008285b0, (g, e) => g.ScriptEnt_AllowSpectateTeam(e));
        // 008494e0 allowtacticalinsertion(bool): gentity.flags 0x400 set when disallowed.
        Method(0x008494e0, (g, e) =>
        {
            uint ent = g.EntityOfEntref(e);
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U32(ent + GE.flags) &= ~EntityFlagNoTacticalInsertion;
            else
                g.mem.U32(ent + GE.flags) |= EntityFlagNoTacticalInsertion;
        });
        // 0084f3f0 depthofplayerinwater(): ps.waterlevel (+0x5b8); the entity prologue only (a non-player faults in retail).
        Method(0x0084f3f0, (g, e) =>
        {
            uint client = g.mem.U32(g.EntityOfEntref(e) + GE.client);
            if (client == 0)
                throw Trap(0x0084f3ff, "depthofplayerinwater on an entity without a client dereferences NULL in retail");
            GscVm.Scr_AddInt(g.inst, g.mem.I32(client + GL.playerState_s.waterlevel));
        });
        Method(0x00828a30, (g, e) => g.ScriptEnt_IsLocalToHost(e));
        // 004af660 getlockonradius(): the held weapon's lockOnRadius (weaponDef + 0x554).
        Method(0x004af660, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(g.mem.U32(client + GL.playerState_s.weapon)).lockOnRadius);
        });
        // 00442450 getlockonspeed(): BG_GetWeaponDef(ps.weapon)->lockOnSpeed (+0x558).
        // The receiver validation and signed integer return match PlayerCmd_getLockOnSpeed (server 0057d4e0).
        Method(0x00442450, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            GscVm.Scr_AddInt(g.inst, g.WeaponDefs.Def(g.mem.U32(client + GL.playerState_s.weapon)).lockOnSpeed);
        });
        // 008289c0 setoffhandvisible(bool): clientState.offhandWeaponVisible (00642860(ent number) + 0x118).
        Method(0x008289c0, (g, e) =>
        {
            uint ent = g.PlayerOfEntref(e);
            int value = GscVm.Scr_GetInt(g.inst, 0);
            g.mem.I32(T6GameMemory.Client(g.mem.I32(ent + GE.s_number)) + (uint)GC.sess_cs + GL.clientState_s.offhandWeaponVisible) = value;
        });
        // 00829fd0 setplacementhint(bool): ps.weapFlags bit 25 cleared for a set value, set otherwise.
        Method(0x00829fd0, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            if (GscVm.Scr_GetInt(g.inst, 0) != 0)
                g.mem.U32(client + GL.playerState_s.weapFlags) &= ~PlacementHintWeapFlag;
            else
                g.mem.U32(client + GL.playerState_s.weapFlags) |= PlacementHintWeapFlag;
        });
        Method(0x008500c0, (g, e) => g.ScriptEnt_SendKillstreakDamageEvent(e));
        // 0041dd60 spawnprotectionactive / 006c1a30 spawnprotectioninactive: ps.eFlags2 bit 9.
        Method(0x0041dd60, (g, e) => g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.eFlags2) |= PlayerScriptBits.EFlags2SpawnProtection);
        Method(0x006c1a30, (g, e) => g.mem.U32(g.PlayerClientOfEntref(e) + GL.playerState_s.eFlags2) &= ~PlayerScriptBits.EFlags2SpawnProtection);
        // 00822cb0 setviewmodel(model): sess.viewmodelIndex (client + 0x54e4) = G_ModelIndex; an empty name is the usage error.
        Method(0x00822cb0, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            string name = g.ParamString(0);
            if (name.Length == 0)
                GscVm.Scr_ParamError(g.inst, 0, "usage: setviewmodel(<model name>)");
            g.mem.I32(client + (uint)GC.AfterSess(GL.clientSession_t.viewmodelIndex + GL.gclient_t.sess)) = g.G_ModelIndex(name);
        });
        // 00822d50 getviewmodel() (PlayerCmd_GetViewmodel): the player prologue ("not an entity" / "entity %i is not a player"),
        // then the model configstring of sess.viewmodelIndex (CS_MODELS 0x436 + index) as a const string.
        Method(0x00822d50, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            int index = g.mem.I32(client + (uint)GC.AfterSess(GL.clientSession_t.viewmodelIndex + GL.gclient_t.sess));
            GscVm.Scr_AddConstString(g.inst, g.sv_configstrings[index + 0x436]);
        });
        // 00829990 clientsyssetstate(index, state) on a player: the same command as the function (00855f70), to that client only.
        Method(0x00829990, (g, e) =>
        {
            uint client = g.PlayerClientOfEntref(e);
            string command = g.ClientSysSetStateCommand();
            g.SV_GameSendServerCommand(g.mem.I32(client + GL.playerState_s.clientNum), 1, command);
        });
        Method(0x00845010, (g, e) => g.ScriptEnt_DetachAll(e));
        Method(0x00828ca0, (g, e) => g.ScriptEnt_BeginLocationSelection(e, LocationSelectionMortar));
        Method(0x00828ce0, (g, e) => g.ScriptEnt_BeginLocationSelection(e, LocationSelectionComLink));
        // 00828c60 beginlocationselection / 00828c80 beginlocationairstrikeselection / 00828cc0 beginlocationartilleryselection /
        // 00828d00 beginlocationnapalmselection: the same routine (00828b20) with the selection types 0 / 2 / 1 / 4.
        Method(0x00828c60, (g, e) => g.ScriptEnt_BeginLocationSelection(e, 0));
        Method(0x00828c80, (g, e) => g.ScriptEnt_BeginLocationSelection(e, 2));
        Method(0x00828cc0, (g, e) => g.ScriptEnt_BeginLocationSelection(e, 1));
        Method(0x00828d00, (g, e) => g.ScriptEnt_BeginLocationSelection(e, 4));
        // 00828d20 endlocationselection(): ps.locationSelectionInfo = 0.
        Method(0x00828d20, (g, e) => g.mem.I32(g.PlayerClientOfEntref(e) + GL.playerState_s.locationSelectionInfo) = 0);
        // 008540d0 getassignedteam(player): the team the party session assigned the client (SV_GetAssignedTeam 005f8e40) as a team name.
        Fn(0x008540d0, g => g.Scr_AddTeam(g.SV_GetAssignedTeam(g.mem.I32(g.Scr_GetEntity(0) + GE.s_number))));
    }

    /// <summary>ps.weapFlags bit 25, the placement hint (setplacementhint 00829fd0).</summary>
    const uint PlacementHintWeapFlag = 0x2000000;

    /// <summary>ps.locationSelectionType of beginlocationmortarselection (3) and beginlocationcomlinkselection (5); the location selector
    /// table (configstrings 0x427.., 15 slots; precachelocationselector) and the radius encoding: a fraction of the map size (default
    /// 0.15) in steps of 1/15 above the selector index (00828c05..00828c4d).</summary>
    const int LocationSelectionMortar = 3, LocationSelectionComLink = 5;
    const int LocationSelectorConfigstring = 0x427, LocationSelectorCount = 0xf;
    const float DefaultLocationRadiusFraction = 0.15f, LocationRadiusSteps = 15.0f, MapRadiusScale = 0.001f;
    const int LocationSelectionRadiusShift = 4;

    // ===== t6mp 00828b20: beginlocationmortarselection / beginlocationcomlinkselection(selector [, radius]) =====
    // The selector precached ("Location selector '%s' was not precached\n"; G_LocationSelectorIndex 005987a0, "" is 0); a radius
    // must be above zero ("Radius of location selector must be greater than zero\n" on parameter 1) and is divided by the minimap's
    // world size when that is positive (else scaled by 0.001), clamped to 0..1; ps.locationSelectionType = the selection kind,
    // ps.locationSelectionInfo = (steps << 4) | selector with steps = round(fraction * 15).
    void ScriptEnt_BeginLocationSelection(scr_entref_t entref, int selectionType)
    {
        uint client = PlayerClientOfEntref(entref);
        int selector = PrecachedSlot(ParamString(0), LocationSelectorConfigstring, LocationSelectorCount, "Location selector");
        float fraction = DefaultLocationRadiusFraction;
        if (GscVm.Scr_GetNumParam(inst) >= 2)
        {
            float radius = (float)GscVm.Scr_GetFloat(inst, 1);
            if (!(0.0 < radius))
                GscVm.Scr_ParamError(inst, 1, "Radius of location selector must be greater than zero\n");
            float mapSize = mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapWorldSize + 4));
            fraction = mapSize > 0.0f && radius > 0.0f ? radius / mapSize : radius * MapRadiusScale;
            if (0.0f > fraction)
                fraction = 0.0f;
            else if (fraction > 1.0f)
                fraction = 1.0f;
        }
        float scaled = fraction * LocationRadiusSteps;
        mem.I32(client + GL.playerState_s.locationSelectionType) = selectionType;
        int steps = (int)Math.Round(scaled + FloatToIntRoundingBias, MidpointRounding.ToEven);
        mem.I32(client + GL.playerState_s.locationSelectionInfo) = (steps << LocationSelectionRadiusShift) | selector;
    }

    // ===== t6mp 00829a22..00829ad9 / 00855f70: the command clientsyssetstate sends =====
    // Index above 8 (unsigned) is "ClientSysSetState - state index (%i) out of bounds (0 - 8)", an empty slot "... unregistered.  Use
    // ClientSysRegister first."; the state (at most 0x3ff characters, spaces as '!') becomes the "s" key of the slot's info string; the
    // command is "0 <index> <info>" (letter 0x30).
    string ClientSysSetStateCommand()
    {
        uint index = (uint)GscVm.Scr_GetInt(inst, 0);
        if (index > ClientSysSlotCount)
            GscVm.Scr_Error(inst, $"ClientSysSetState - state index ({(int)index}) out of bounds (0 - {ClientSysSlotCount})", false);
        string cs = SV_GetConfigstring(ClientSysConfigstring + (int)index);
        if (cs.Length == 0)
            GscVm.Scr_Error(inst, $"ClientSysSetState - state index ({index}) unregistered.  Use ClientSysRegister first.", false);
        string state = ParamString(1);
        if (state.Length > 0x3ff)
            state = state[..0x3ff];
        return $"{(char)ClientSysCommandLetter} {index} {Info_SetValueForKey(cs, "s", state.Replace(' ', '!'))}";
    }

    /// <summary>The client-system state slots (clientsysregister: 8, the bounds test allows 8 itself, retail's own off-by-one), their
    /// configstrings from 0x3e8, and the server command letter of a state change (0x30).</summary>
    const uint ClientSysSlotCount = 8, ClientSysCommandLetter = 0x30;
    const int ClientSysConfigstring = 0x3e8;

    // ===== t6mp 00845010 -> 006a34d0: detachall() =====
    // The attached model and tag names (19 slots, entity + 0x2ac / 0x2d2) are cleared (the tag strings released) and the ignore-collision
    // mask zeroed. A client entity is done there; any other entity goes on to rebuild its DObj (G_EntDetachAll, GEntityModel.cs).
    void ScriptEnt_DetachAll(scr_entref_t entref) => G_EntDetachAll(EntityOfEntref(entref));

    // ===== t6mp 008285b0: allowspectateteam(team, bool) =====
    // The team mask: "none" bit 0, "freelook" bit 10, "localplayers" bit 11 (GSpectator's NoSpectate* bits), else 1 << team. A set
    // value allows (clears the bits of sess.noSpectate), a clear one forbids them.
    void ScriptEnt_AllowSpectateTeam(scr_entref_t entref)
    {
        uint client = PlayerClientOfEntref(entref);
        ushort name = (ushort)GscVm.Scr_GetConstString(inst, 0);
        uint mask;
        if (name == scr_const["none"])
            mask = 1;
        else if (name == scr_const["freelook"])
            mask = 1u << NoSpectateLockedToFollow;
        else if (name == scr_const["localplayers"])
            mask = 1u << NoSpectateLocalPlayerRule;
        else
            mask = 1u << Scr_GetTeam(0);
        uint noSpectate = client + (uint)GC.AfterSess(GL.clientSession_t.noSpectate + GL.gclient_t.sess);
        if (GscVm.Scr_GetInt(inst, 1) != 0)
            mem.U32(noSpectate) &= ~mask;
        else
            mem.U32(noSpectate) |= mask;
    }

    // ===== t6mp 00828a30: islocaltohost() =====
    // 0 on a dedicated server (the "dedicated" dvar) or for a client number outside 0..17; else whether this client is the player on
    // the host's machine (retail compares the client's xuid, svs xuid table 029287b0, with local player 0's xuid; the port keeps no xuids:
    // the client that connected over the local address is that player).
    void ScriptEnt_IsLocalToHost(scr_entref_t entref)
    {
        uint ent = PlayerOfEntref(entref);
        if (DvarInt("dedicated") != 0)
        {
            GscVm.Scr_AddInt(inst, 0);
            return;
        }
        int clientIndex = mem.I32(mem.U32(ent + GE.client) + GC.sess_cs + GL.clientState_s.clientIndex);
        bool local = clientIndex >= 0 && clientIndex < T6GameMemory.MAX_CLIENTS && svs_clients[clientIndex].isLocalAddress;
        GscVm.Scr_AddInt(inst, local ? 1 : 0);
    }

    // ===== t6mp 008500c0: sendkillstreakdamageevent([parameter]) =====
    // A temp entity EV_KILLSTREAK_DAMAGE (0x7a) at the origin 0 with eventParm = the parameter (0 when absent), visible to this player
    // only.
    const int EventKillstreakDamage = 0x7a;

    void ScriptEnt_SendKillstreakDamageEvent(scr_entref_t entref)
    {
        uint ent = EntityOfEntref(entref);
        uint temp = G_TempEntity([0f, 0f, 0f], EventKillstreakDamage);
        mem.I32(temp + (uint)(GL.gentity_t.s + GL.entityState_s.eventParm)) = GscVm.Scr_GetNumParam(inst) >= 1 ? GscVm.Scr_GetInt(inst, 0) : 0;
        SetVisibleToClientOnly(temp, mem.I32(mem.U32(ent + GE.client) + GL.playerState_s.clientNum));
    }

    // The temp entity's clientMask: every bit set, then the player's own cleared (00850128..0085014e / 0085011e..0085014e).
    void SetVisibleToClientOnly(uint temp, int clientNum)
    {
        uint mask = temp + (uint)(GL.gentity_t.s + GL.entityState_s.clientMask);
        mem.U32(mask) = 0xffffffffu;
        mem.U32(mask + (uint)(clientNum >> 5) * 4) &= ~(1u << (clientNum & 0x1f));
    }
}
