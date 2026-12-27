namespace T6.Game;

// ============================================================================
// bg_misc: playerState_s -> entityState_s for a player entity (BG_PlayerStateToEntityState and its parts), and
// G_PlayerStateToEntityStateExtrapolate. t6mp layout throughout (entityState_s at the entity's start, +0xf8 bytes).
// ============================================================================

internal sealed partial class T6ServerGame
{
    // The event filter tables of BG_PlayerToEntityProcessEvents_Internal (t6mp 00c8baa4 serverOnlyEvents, 00c8ba74
    // singleClientEvents; each list ends at the first value <= 0): events that never reach the entity state.
    static readonly int[] s_serverOnlyEvents = [0x28, 0x17, 0x16, 0x1d];
    static readonly int[] s_singleClientEvents = [8, 9, 0xa, 0xea, 0x31, 0x10, 0x11, 0x31, 0x37, 0x43, 0x44];

    const uint EntityStateEvents = GL.entityState_s.events, EntityStateEventParms = GL.entityState_s.eventParms;

    // ===== t6mp 00573a80 (server): G_PlayerStateToEntityStateExtrapolate(ps, s, time) =====
    // pos.trDelta = ps.velocity, pos.trTime = time, trDuration = 0x32; the plain conversion (snap, handler 1); then the
    // position trajectory is TR_LINEAR_STOP-like type 4.
    void G_PlayerStateToEntityStateExtrapolate(uint client, uint ent, int time)
    {
        for (int i = 0; i < 3; ++i)
            mem.F32(ent + GE.s_pos + GL.trajectory_t.trDelta + (uint)i * 4) = mem.F32(client + GL.playerState_s.velocity + (uint)i * 4);
        mem.I32(ent + GE.s_pos + GL.trajectory_t.trTime) = time;
        mem.I32(ent + GE.s_pos + GL.trajectory_t.trDuration) = 0x32;
        BG_PlayerStateToEntityState(client, ent, 1, 1);
        mem.U8(ent + GE.s_pos + GL.trajectory_t.trType) = 4;
    }

    // ===== t6mp 004ea960 (server 00842dc0): BG_PlayerStateToEntityState(ps, s, snap, handler) =====
    void BG_PlayerStateToEntityState(uint client, uint ent, int snap, byte handler)
    {
        BG_PlayerToEntitySetTrajectory(client, ent, snap);
        uint lerp = ent + GE.s_lerp;
        mem.U32(lerp + GL.LerpEntityState.eFlags) = mem.U32(client + GL.playerState_s.eFlags);
        mem.U32(lerp + GL.LerpEntityState.eFlags2) = mem.U32(client + GL.playerState_s.eFlags2);
        mem.U32(lerp + GL.LerpEntityState.clientFields) = mem.U32(client + GL.playerState_s.entityStateClientFields);
        if (mem.I32(client + GL.playerState_s.pm_type) >= 10)
            mem.U32(lerp + GL.LerpEntityState.eFlags) |= EntityFlags.DeadBody;
        else
            mem.U32(lerp + GL.LerpEntityState.eFlags) &= ~EntityFlags.DeadBody;
        if ((mem.U32(client + GL.playerState_s.pm_flags) & T6PmFlags.Ads) != 0)
            mem.U32(lerp + GL.LerpEntityState.eFlags) |= EntityFlags.AimingDownSights;
        else
            mem.U32(lerp + GL.LerpEntityState.eFlags) &= ~EntityFlags.AimingDownSights;
        BG_PlayerToEntitySetMisc(client, ent);
        BG_PlayerToEntitySetPitchAngles(client, ent);
        BG_PlayerToEntityProcessEvents(client, ent, handler);
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        int moveType = mem.I32(client + GL.playerState_s.moveType);
        mem.I32(ClientInfo(clientNum) + 0x5e0) = moveType;
        mem.I32(ClientInfo(clientNum) + 0x5e4) = moveType >> 31;
        mem.I32(ent + GL.entityState_s.loopSoundId) = mem.I32(client + GL.playerState_s.loopSoundId);
        mem.I16(ent + GL.entityState_s.loopSoundFade) = (short)mem.I32(client + GL.playerState_s.loopSoundFade);
        if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.InVehicle) != 0)
        {
            mem.I16(ent + GL.entityState_s.otherEntityNum) = mem.I16(client + GL.playerState_s.viewlocked_entNum);
            uint u = lerp + GL.LerpEntityState.u;
            mem.U8(u + 0x1f) = (byte)mem.I32(client + GL.playerState_s.vehicleAnimBoneIndex);   // t6mp s+0x73
            mem.U8(u + 0x20) = (byte)mem.I32(client + GL.playerState_s.vehiclePos);             // t6mp s+0x74
            mem.U8(u + 0x1e) = (byte)mem.I32(client + GL.playerState_s.vehicleType);            // t6mp s+0x72
        }
    }

    static float RoundHalfAway(float v) => (float)(int)(v + (v < 0f ? -0.5f : 0.5f));

    // ===== t6mp 00940440 (server 00842c30): BG_PlayerToEntitySetTrajectory(ps, s, snap) =====
    void BG_PlayerToEntitySetTrajectory(uint client, uint ent, int snap)
    {
        uint pos = ent + GE.s_pos, apos = ent + GE.s_apos;
        mem.U8(pos + GL.trajectory_t.trType) = 1;
        mem.I32(pos + GL.trajectory_t.trDuration) = 0;
        mem.I32(pos + GL.trajectory_t.trTime) = 0;
        mem.Clear(pos + GL.trajectory_t.trDelta, 12);
        for (int i = 0; i < 3; ++i)
            mem.F32(pos + GL.trajectory_t.trBase + (uint)i * 4) = mem.F32(client + GL.playerState_s.origin + (uint)i * 4);
        mem.U8(apos + GL.trajectory_t.trType) = 1;
        mem.I32(apos + GL.trajectory_t.trDuration) = 0;
        mem.I32(apos + GL.trajectory_t.trTime) = 0;
        mem.Clear(apos + GL.trajectory_t.trDelta, 12);
        if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.TurretMask) == 0
            && mem.I32(client + GL.playerState_s.vehicleState + GL.PlayerVehicleState.entity) == 0x3ff)
            for (int i = 0; i < 3; ++i)
                mem.F32(apos + GL.trajectory_t.trBase + (uint)i * 4) = mem.F32(client + GL.playerState_s.viewangles + (uint)i * 4);
        mem.I32(ent + GE.s_lerp + GL.LerpEntityState.u + 4) = mem.I16(client + GL.playerState_s.movementDir);
        if (snap != 0)
        {
            for (int i = 0; i < 3; ++i)
            {
                uint p = pos + GL.trajectory_t.trBase + (uint)i * 4, a = apos + GL.trajectory_t.trBase + (uint)i * 4;
                mem.F32(p) = RoundHalfAway(mem.F32(p));
                mem.F32(a) = RoundHalfAway(mem.F32(a));
            }
        }
    }

    uint FindHeldWeaponAddr(uint client, uint weapon)
    {
        if ((weapon & 0xff) == 0)
            return 0;
        for (int i = 0; i < T6PlayerState.MaxHeldWeapons; ++i)
        {
            uint addr = client + (uint)(GL.playerState_s.heldWeapons + i * GL.PlayerHeldWeapon.Size);
            if (mem.U32(addr + GL.PlayerHeldWeapon.weapon) == weapon)
                return addr;
        }
        return 0;
    }

    // ===== t6mp 009406e0 (server 00842a40): BG_PlayerToEntitySetMisc(ps, s) =====
    // legs / torso animation, lean (lerp.u.loopFx.cullDist), otherEntityNum on a turret, eType (1 when otherFlags & 6,
    // else 5), clientNum, ground entity, s.weapon, lastStandPrevWeapon. The weapon-model / camo / heat fields of the
    // player entity need bg_weaponVariantDefs and BG_GetPlayerWeaponModel / BG_PlayerWeaponOptions (G5).
    void BG_PlayerToEntitySetMisc(uint client, uint ent)
    {
        mem.I32(ent + GL.entityState_s.un2) = mem.I16(client + GL.playerState_s.legsAnim);
        mem.I32(ent + GL.entityState_s.un2 + 4) = mem.I16(client + GL.playerState_s.torsoAnim);
        mem.F32(ent + GE.s_lerp + GL.LerpEntityState.u) = mem.F32(client + GL.playerState_s.leanf);
        if ((mem.U32(client + GL.playerState_s.eFlags) & EntityFlags.TurretMask) != 0)
            mem.I16(ent + GL.entityState_s.otherEntityNum) = mem.I16(client + GL.playerState_s.viewlocked_entNum);
        mem.I16(ent + GL.entityState_s.eType) = (short)((mem.U32(client + GL.playerState_s.otherFlags) & 6) == 0 ? 5 : 1);
        mem.U8(ent + GL.entityState_s.clientNum) = (byte)mem.I32(client + GL.playerState_s.clientNum);
        uint weaponData = mem.U32(client + GL.playerState_s.weapon);
        mem.U32(ent + GL.entityState_s.weapon) = weaponData;
        mem.U32(ent + GL.entityState_s.lastStandPrevWeapon) = mem.U32(client + GL.playerState_s.lastStandPrevWeapon);
        mem.I16(ent + GL.entityState_s.groundEntityNum) = (short)mem.I32(client + GL.playerState_s.groundEntityNum);
        uint primary = WeaponDefs.Def(weaponData).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE
            ? mem.U32(client + GL.playerState_s.lastWeaponAltModeSwitch) : weaponData;
        uint stowedWeapon = mem.U32(client + GL.playerState_s.stowedWeapon);
        uint offHandWeapon = mem.U32(client + GL.playerState_s.offHandWeapon);
        uint meleeWeapon = mem.U32(client + GL.playerState_s.meleeWeapon);
        uint u = ent + GE.s_lerp + GL.LerpEntityState.u;
        mem.I32(u + 8) = mem.I32(client + GL.playerState_s.moveType);
        mem.U32(u + 12) = primary;
        mem.U32(u + 16) = stowedWeapon;
        mem.U32(u + 20) = offHandWeapon;
        mem.U32(u + 24) = meleeWeapon;
        mem.U8(ent + GL.entityState_s.weaponModel) = BG_GetPlayerWeaponModel(client, weaponData);
        uint primaryHeld = FindHeldWeaponAddr(client, primary);
        uint stowedHeld = FindHeldWeaponAddr(client, stowedWeapon);
        uint meleeHeld = FindHeldWeaponAddr(client, meleeWeapon);
        uint weaponHeld = primary == weaponData ? primaryHeld : FindHeldWeaponAddr(client, weaponData);
        uint options = primaryHeld != 0 ? mem.U32(primaryHeld + GL.PlayerHeldWeapon.options) : 0u;
        uint stowedOptions = stowedHeld != 0 ? mem.U32(stowedHeld + GL.PlayerHeldWeapon.options) : 0u;
        mem.U32(ent + GL.entityState_s.renderOptions) = (options & 0xf80fffffu)
            | ((stowedOptions >> 15 & 0x1fu) << 22) | ((stowedOptions & 0x6000u) << 7);
        mem.U8(u + 28) = (byte)((meleeHeld != 0 ? mem.U32(meleeHeld + GL.PlayerHeldWeapon.options) : 0u) & 0x7f);
        mem.U8(u + 29) = BG_GetPlayerWeaponModel(client, meleeWeapon);
        mem.U8(u + 33) = (byte)(stowedOptions & 0x7f);
        float heatPercent = weaponHeld != 0 ? mem.F32(weaponHeld + GL.PlayerHeldWeapon.heatPercent) : 0f;
        mem.U8(u + 34) = (byte)Math.Clamp((int)(heatPercent * .01f * 255f), 0, 255);
    }

    // ===== t6mp 004b3740 (server 00842870): BG_PlayerToEntitySetPitchAngles(ps, s) =====
    // The prone aim angles: only a prone (viewHeightTarget 0xb) or standing-in-air-free (0x16, waterlevel 0) player has
    // them; scaled by the view-height lerp. fAimUpDown s+0x98, fAimLeftRight s+0x9c, proneLegsAngle s+0x77.
    void BG_PlayerToEntitySetPitchAngles(uint client, uint ent)
    {
        int target = mem.I32(client + GL.playerState_s.viewHeightTarget);
        int water = mem.I32(client + GL.playerState_s.waterlevel);
        bool aims = target == 0x16 ? water == 0 : target == 0xb;
        if (!aims)
        {
            mem.F32(ent + 0x98) = 0f;
            mem.F32(ent + 0x9c) = 0f;
            return;
        }
        float factor;
        if (mem.I32(client + GL.playerState_s.viewHeightLerpTime) == 0)
            factor = 1.0f;
        else
        {
            int lerpTarget = mem.I32(client + GL.playerState_s.viewHeightLerpTarget);
            int denom = lerpTarget == 0xb ? 600 : lerpTarget == 0x28 ? (mem.I32(client + GL.playerState_s.viewHeightLerpDown) != 0 ? 200 : 400) : 200;
            factor = (float)(mem.I32(client + GL.playerState_s.commandTime) - mem.I32(client + GL.playerState_s.viewHeightLerpTime)) / denom;
            if (!(factor >= 0f))
                factor = 0f;
            else if (factor > 1f)
                factor = 1f;
            if (mem.I32(client + GL.playerState_s.viewHeightLerpDown) == 0)
                factor = 1.0f - factor;
        }
        mem.F32(ent + 0x98) = Norm180(mem.F32(client + GL.playerState_s.fTorsoPitch)) * factor;
        mem.F32(ent + 0x9c) = Norm180(mem.F32(client + GL.playerState_s.fWaistPitch)) * factor;
        // 004b38c9..004b3909: AngleNormalize360(proneDirection) (62c920, left on the x87 stack) * (1/360) * 255, truncated
        // (the control word is set to round toward zero) into the low byte.
        float legs = T6Angles.Normalize360(mem.F32(client + GL.playerState_s.proneDirection));
        mem.U8(ent + 0x77) = (byte)(int)((double)legs * (double)(1f / 360f) * 255.0);
    }

    /// <summary>(v / 360 - floor(v / 360 + 0.5)) * 360 (AngleNormalize180 as the retail inlines it).</summary>
    static float Norm180(float v)
    {
        float t = v * (1f / 360f);
        return (t - MathF.Floor(t + 0.5f)) * 360f;
    }

    // ===== t6mp 00842810 (server): BG_PlayerToEntityProcessEvents(ps, s, handler) =====
    void BG_PlayerToEntityProcessEvents(uint client, uint ent, byte handler)
    {
        ProcessEventsInternal(ent, handler, client + GL.playerState_s.predictableEventSequence,
            client + GL.playerState_s.predictableEventSequenceOld, client + GL.playerState_s.predictableEvents,
            client + GL.playerState_s.predictableEventParms);
        ProcessEventsInternal(ent, handler, client + GL.playerState_s.unpredictableEventSequence,
            client + GL.playerState_s.unpredictableEventSequenceOld, client + GL.playerState_s.unpredictableEvents,
            client + GL.playerState_s.unpredictableEventParms);
        mem.U8(ent + GL.entityState_s.eventParm) = 0;
    }

    // ===== t6mp 009405d0 (server 00842700): BG_PlayerToEntityProcessEvents_Internal =====
    // Each event since the last conversion goes through the handler's playerEvent callback (handler 1: G_PlayerEvent
    // 005c5630, events 0x20..0x23 and 0x38 fire weapons: G5), and, unless server-only or single-client, is appended to
    // the entity state's event ring.
    void ProcessEventsInternal(uint ent, byte handler, uint seqAddr, uint oldSeqAddr, uint eventsAddr, uint parmsAddr)
    {
        int seq = mem.I16(seqAddr);
        int start = mem.I16(oldSeqAddr);
        if (seq + 0x40 < start)
            start = (short)(start - 0x100);
        if (seq <= start)
        {
            mem.I16(oldSeqAddr) = (short)seq;
            return;
        }
        for (int u = start; u < seq; ++u)
        {
            int ev = mem.I32(eventsAddr + (uint)((u & 3) * 4));
            uint parm = mem.U32(parmsAddr + (uint)((u & 3) * 4));
            if (handler == 1 && ((ev >= 0x20 && ev <= 0x23) || ev == 0x38))
                G_PlayerEvent(mem.I32(ent + GE.s_number), ev);
            if (Array.IndexOf(s_serverOnlyEvents, ev) >= 0 || Array.IndexOf(s_singleClientEvents, ev) >= 0 || ev == 0)
                continue;
            int slot = mem.U16(ent + GL.entityState_s.eventSequence) & 3;
            mem.U8(ent + EntityStateEvents + (uint)slot) = (byte)ev;
            mem.U32(ent + EntityStateEventParms + (uint)slot * 4) = parm;
            mem.U16(ent + GL.entityState_s.eventSequence) = (ushort)((mem.U16(ent + GL.entityState_s.eventSequence) + 1) & 0xff);
        }
        mem.I16(oldSeqAddr) = (short)seq;
    }
}
