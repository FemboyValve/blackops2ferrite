using System.Numerics;
using T6.Content.Gsc;
using VD = T6.Content.Loader.L.VehicleDef;
using VH = T6.Game.GL.vehicle_t;
using WD = T6.Content.Loader.L.WeaponDef;
using WV = T6.Content.Loader.L.WeaponVariantDef;

namespace T6.Game;

// ============================================================================
// The player's use system: the use list, the cursor hint and the activate / hold / double-tap commands that make a trigger
// (trigger_use, trigger_use_touch, trigger_radius, trigger_box, trigger_radius_use), an item, a grenade to throw back or a
// turret the player's "trigger" / "touch" target. The Zombies purchases (wall weapons, doors, debris, perks, the mystery
// box: unitriggers and trigger_use brushes) all reach their scripts through Player_UseEntity's "trigger" notify.
//
// Authority: t6zm (Player_UpdateActivate 0046a400, Player_ActivateCmd 0086b5d0, Player_ActivateHoldCmdAllowed 0086b6e0,
// Player_ActivateDoubleTapCmd 0086b750, Player_ActivateHoldCmd 0086b960, Player_UseEntity 0086b520, Player_GetUseList
// 0086ba50, Player_UpdateCursorHints 005f9020, Player_GetItemCursorHint 0086b880, Player_SetTurretDropHint 0086b8f0,
// trigger_skip_team 0086b810, uselist_skip_team 0086b840, the use-list order 0086b7f0). t6zm is the Zombies build: its use
// list has the Zombies constants and dvars unconditionally; the multiplayer arm (t6mp 0086cf80 and the recovered dedicated
// server's sSessionModeState & 0x10 tests, Game/Server player_use_mp.cpp / source_part94.cpp) differs only where the
// session-mode tests below say so.
// ============================================================================

internal sealed partial class T6ServerGame
{
    /// <summary>useList_t: the entity and its score (8 bytes; the order sorts ascending on the score).</summary>
    internal struct UseListEntry
    {
        public uint Ent;
        public float Score;
    }

    // t6zm 0086b7f0: compare_use(a, b) = b.score > a.score (comiss [b+4], [a+4]; ja).
    readonly struct UseListLess : ISpawnLess<UseListEntry>
    {
        public bool Less(in UseListEntry a, in UseListEntry b) => a.Score < b.Score;
    }

    bool ZombiesSession => (env_.SessionModeState() & 0x10) != 0;

    const uint EntAbsMin = GL.gentity_t.r + GL.entityShared_t.absmin, EntAbsMax = GL.gentity_t.r + GL.entityShared_t.absmax;

    ushort ClassnameOf(uint ent) => mem.U16(ent + GE.classname);

    // ===== t6zm 0046a400: Player_UpdateActivate(ent) (server 006344d0) =====
    // ps.weapFlags loses bits 0 and 0x20000. The double-tap button (button_bits[1] bit 13) runs only the double-tap
    // command. A use-hold entity or a mount with the use button just released sets weapFlags 1 | 0x20000 (the reload
    // the release grants). Else a latched use / usereload / reload-held button (bits 26, 27, 28) runs Player_ActivateCmd;
    // without a use-hold entity, an activate result or a mount, a latched use button sets the same weapFlags; with one,
    // a held use or reload-held button runs the hold command, and useButtonDone is set.
    internal void Player_UpdateActivate(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        mem.U32(client + GL.playerState_s.weapFlags) &= ~1u;
        mem.U32(client + GL.playerState_s.weapFlags) &= ~0x20000u;
        uint buttons0 = mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits));
        uint buttons1 = mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits) + 4);
        uint old0 = mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.oldbutton_bits));
        uint latched0 = mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.latched_button_bits));
        uint useHold = client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity);
        bool mount = mem.U8(client + GL.playerState_s.mountAvailable) != 0;
        if ((buttons1 >> 13 & 1) != 0)                                                          // 0046a434
        {
            Player_ActivateDoubleTapCmd(ent);
            return;
        }
        if ((mem.U16(useHold) != 0 || mount) && (old0 >> 26 & 1) != 0 && (buttons0 >> 26 & 1) == 0)
        {
            SetActivateReleaseFlags(client);                                                    // 0046a4c2
            return;
        }
        bool activated = false;
        if ((latched0 >> 28 & 1) != 0 || (latched0 >> 26 & 1) != 0 || (latched0 >> 27 & 1) != 0)
            activated = Player_ActivateCmd(ent);                                                // 0046a497 0086b5d0
        if (mem.U16(useHold) == 0 && !activated && mem.U8(client + GL.playerState_s.mountAvailable) == 0)
        {
            if ((mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.latched_button_bits)) >> 26 & 1) != 0)
                SetActivateReleaseFlags(client);
            return;
        }
        uint held = mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits));
        if ((held >> 28 & 1) != 0 || (held >> 26 & 1) != 0)
            Player_ActivateHoldCmd(ent);                                                        // 0046a4fc 0086b960
        mem.I32(mem.U32(ent + GE.client) + (uint)GC.AfterSess(GL.gclient_t.useButtonDone)) = 1;  // 0046a507
    }

    void SetActivateReleaseFlags(uint client)
    {
        mem.U32(client + GL.playerState_s.weapFlags) |= 1;
        mem.U32(client + GL.playerState_s.weapFlags) |= 0x20000;
    }

    // ===== t6zm 0086b5d0: Player_ActivateCmd(ent) (server 00633fe0) =====
    // Not with the script system inactive (false). The use-hold handle is cleared. An active player (on a turret or a
    // mount) dismounts unless ps.eFlags2 0x10000000: active = 2 when on a turret (ps.eFlags 0x300), else 0; true. Else a
    // player on a turret / mount (eFlags 0x14000) has the use button done; with pm_flags 4 / 0x8000 or a weapon state in
    // 0x16..0x22 nothing more (true). No hint and no mount: false; the hinted entity (or the mount, 0x3ff) becomes the
    // use-hold entity, useHoldTime = level.time: true.
    bool Player_ActivateCmd(uint ent)
    {
        if (!Scr_IsSystemActive())                                                              // 0086b5d4 006d6930
            return false;
        uint client = mem.U32(ent + GE.client);
        uint useHold = client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity);
        EntHandle_SetEnt(useHold, 0);                                                           // 0086b5f1 005ab590
        if (mem.U8(ent + GL.gentity_t.active) != 0)
        {
            if ((mem.U32(client + GL.playerState_s.eFlags2) & 0x10000000) == 0)
                mem.U8(ent + GL.gentity_t.active) = (mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0 ? (byte)2 : (byte)0;
            return true;
        }
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x14000) != 0)
            mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.useButtonDone)) = 1;
        uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
        int weaponstate = mem.I32(client + GL.playerState_s.weaponstate);
        if ((pmFlags & 4) != 0 || (pmFlags & 0x8000) != 0 || weaponstate is >= 0x16 and <= 0x1d || weaponstate is >= 0x1e and <= 0x22)
            return true;
        bool mount = mem.U8(client + GL.playerState_s.mountAvailable) != 0;
        if (mem.I32(client + GL.playerState_s.cursorHint) == 0 && !mount)
            return false;
        int hinted = mem.I32(client + GL.playerState_s.cursorHintEntIndex);
        if (hinted == 0x3ff)
        {
            if (!mount)
                return false;
        }
        else
            EntHandle_SetEnt(useHold, T6GameMemory.Ent(hinted));                                // 0086b6b7
        mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.useHoldTime)) = level_time;            // 0086b6c8
        return true;
    }

    // ===== t6zm 0086b750: Player_ActivateDoubleTapCmd(ent) (server 00634420) =====
    // With the script system active and a use-hold entity, past g_useholdspawndelay since the spawn, outside weapon states
    // 0x2c..0x2e, off a turret and without pm_flags 4: "trigger_use_doubletap" (the player) on the use-hold entity.
    void Player_ActivateDoubleTapCmd(uint ent)
    {
        if (!Scr_IsSystemActive())
            return;
        uint client = mem.U32(ent + GE.client);
        ushort hold = mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity));
        if (hold == 0)
            return;
        if (level_time - mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastSpawnTime)) < DvarInt("g_useholdspawndelay"))
            return;
        int weaponstate = mem.I32(client + GL.playerState_s.weaponstate);
        if (weaponstate is 0x2c or 0x2d or 0x2e || (mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0 ||
            (mem.U32(client + GL.playerState_s.pm_flags) & 4) != 0)
            return;
        Scr_AddEntity(ent);                                                                     // 0086b7d3 0055b500
        GscVm.Scr_NotifyNum(inst, mem.I32(T6GameMemory.Ent(hold - 1) + GE.s_number), 0, scr_const["trigger_use_doubletap"], 1);
    }

    // ===== t6zm 0086b960: Player_ActivateHoldCmd(eax = ent) (server 00634310) =====
    // With the script system active and a use-hold entity or a mount, past g_useholdspawndelay since the spawn, and the use
    // button either up or held for 250 ms (level.time - useHoldTime >= 0xfa): a mount deploys the turret (Mount_CanPlayer
    // DeployTurret, nobody near on a turret: weapFlags 0x1000 and the predictable event 0x29), else the use-hold entity is
    // used when Player_ActivateHoldCmdAllowed.
    void Player_ActivateHoldCmd(uint ent)
    {
        if (!Scr_IsSystemActive())
            return;
        uint client = mem.U32(ent + GE.client);
        ushort hold = mem.U16(client + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity));
        bool mount = mem.U8(client + GL.playerState_s.mountAvailable) != 0;
        if (hold == 0 && !mount)
            return;
        if (level_time - mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.lastSpawnTime)) < DvarInt("g_useholdspawndelay"))
            return;
        if ((mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.button_bits)) >> 26 & 1) != 0 &&
            level_time - mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.useHoldTime)) < 0xfa)
            return;
        if (mount)
        {
            // 0086b9d9..0086ba1b (t6mp 0086cb30 is a byte twin): nothing unless the player can deploy and nobody near is on
            // a turret; else weapFlags 0x1000 (the low dword of the 64-bit flags) and the predictable event 0x29.
            if (!Mount_CanPlayerDeployTurret(client))                                           // 0086b9da 006ffc30
                return;
            if (Player_IsPlayerUsingTurretNearby(ent))                                          // 0086b9e7 006bfe90 (t6mp 005e1390)
                return;
            mem.U32(client + GL.playerState_s.weapFlags) |= 0x1000;                             // 0086b9fc
            BG_AddPredictableEventToPlayerstate(0x29, 0, client);                               // 0086ba11 0049fe30
            return;
        }
        if (Player_ActivateHoldCmdAllowed(ent))
            Player_UseEntity(ent, T6GameMemory.Ent(hold - 1));                                  // 0086ba3a 0086b520
    }

    // ===== t6zm 006ffc30: Mount_CanPlayerDeployTurret(ps) (t6mp 006edf60, byte twin) =====
    // Not in weapon states 1..5, 0xb..0x22, 0x24..0x26 or 0x2c..0x2e; off a turret (ps.eFlags 0x300); with ammo in the
    // current weapon's clip (BG_GetAmmoInClip 005ff5e0 > 0); and with none of pm_flags 0x2e00c, where a prone player
    // (pm_flags 1) ignores 0x4000.
    bool Mount_CanPlayerDeployTurret(uint client)
    {
        int weaponstate = mem.I32(client + GL.playerState_s.weaponstate);                       // 006ffc35
        if (weaponstate is >= 1 and <= 5 or >= 0xb and <= 0x22 or >= 0x24 and <= 0x26 or >= 0x2c and <= 0x2e)
            return false;
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0)                           // 006ffce0
            return false;
        var ps = LoadPlayerState(T6GameMemory.Ent(mem.I32(client + GL.playerState_s.clientNum)));
        if (T6BgWeaponsAmmo.GetAmmoInClip(WeaponDefs, ps, mem.U32(client + GL.playerState_s.weapon)) <= 0)   // 006ffcf4 005ff5e0
            return false;
        uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);                             // 006ffd00
        if ((pmFlags & 1) != 0)
            pmFlags &= ~0x4000u;
        return (pmFlags & 0x2e00c) == 0;
    }

    // ===== t6zm 0049fe30: BG_AddPredictableEventToPlayerstate(newEvent, eventParm, ps) =====
    // A nonzero event goes to slot predictableEventSequence & 3 (a signed short) with its parm; the sequence advances
    // modulo 0x100.
    void BG_AddPredictableEventToPlayerstate(int newEvent, int eventParm, uint client)
    {
        if (newEvent == 0)
            return;
        uint sequence = client + GL.playerState_s.predictableEventSequence;
        int slot = mem.I16(sequence) & 3;                                                       // 0049fe3c
        mem.I32(client + GL.playerState_s.predictableEvents + (uint)slot * 4) = newEvent;
        mem.I32(client + GL.playerState_s.predictableEventParms + (uint)slot * 4) = eventParm;
        mem.U16(sequence) = (ushort)((mem.U16(sequence) + 1) & 0xff);                           // 0049fe5f
    }

    // ===== t6zm 0086b6e0: Player_ActivateHoldCmdAllowed(eax = ent) (server 006342a0) =====
    // Not in weapon states 1..5 or 0x2c..0x2e, off a turret, without pm_flags 4 and with no view lock; in a Zombies session
    // (t6zm unconditionally) not while previouslyBeganWeaponRaise.
    bool Player_ActivateHoldCmdAllowed(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        int weaponstate = mem.I32(client + GL.playerState_s.weaponstate);
        if (weaponstate is 0x2c or 0x2d or 0x2e || (mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0 ||
            (mem.U32(client + GL.playerState_s.pm_flags) & 4) != 0 || mem.U16(client + GL.playerState_s.viewlocked_entNum) != 0x3ff ||
            weaponstate is >= 1 and <= 5)
            return false;
        return !ZombiesSession || mem.U8(client + (uint)GC.AfterSess(GL.gclient_t.previouslyBeganWeaponRaise)) == 0;
    }

    // ===== t6zm 0086b520: Player_UseEntity(edi = player, esi = useEnt) (server 00633eb0) =====
    // An item: "touch" (the player) on it, active = 1, its handler's touch (item, player, 0). A turret the player cannot
    // use: nothing. Anything else: "trigger" (the player) on it and its handler's use (useEnt, player, player). Then the
    // use-hold handle is cleared.
    void Player_UseEntity(uint player, uint useEnt)
    {
        short eType = mem.I16(useEnt + GE.s_eType);
        if (eType == 3)
        {
            Scr_AddEntity(player);                                                              // 0086b530 0055b500
            GscVm.Scr_NotifyNum(inst, mem.I32(useEnt + GE.s_number), 0, scr_const["touch"], 1);   // 0086b540 0069f070
            mem.U8(useEnt + GL.gentity_t.active) = 1;
            uint touch = EntityTouch(mem.U8(useEnt + GE.handler));
            if (touch != 0)
                EntityTouchCall(touch, useEnt, player, touched: false);
        }
        else if (eType != 0xb || G_IsTurretUsable(useEnt, player))
        {
            Scr_AddEntity(player);
            GscVm.Scr_NotifyNum(inst, mem.I32(useEnt + GE.s_number), 0, scr_const["trigger"], 1);   // 0086b591
            G_CallEntityUse(useEnt, player, player);                                            // 0086b5b3: entityHandlers[handler].use
        }
        EntHandle_SetEnt(mem.U32(player + GE.client) + (uint)GC.AfterSess(GL.gclient_t.useHoldEntity), 0);
    }

    // ===== t6zm 0086b810: trigger_skip_team(ecx = trigger, edx = team) (server 00634620) =====
    // With the trigger's excludeTeam (+0x23f): skip its own team; else skip every other team.
    bool trigger_skip_team(uint trigger, int team)
    {
        int own = mem.U8(trigger + GL.gentity_t.team);
        if (mem.U8(trigger + 0x23f) != 0)
            return own == team;
        return own != team;
    }

    // ===== t6zm 0086b840: uselist_skip_team(eax = trigger, edx = team) =====
    // Never with +0x23e (the use list ignores its team); a team of 0xff (none) is always skipped; else trigger_skip_team.
    bool uselist_skip_team(uint trigger, int team)
    {
        if (mem.U8(trigger + 0x23e) != 0)
            return false;
        if (mem.U8(trigger + GL.gentity_t.team) == 0xff)
            return true;
        return trigger_skip_team(trigger, team);
    }

    // ===== t6zm 0062f550: G_EntIsLinkedTo(ent, parent): ent's tagInfo names parent as its parent =====
    bool G_EntIsLinkedTo(uint ent, uint parent)
    {
        uint tagInfo = mem.U32(ent + GL.gentity_t.tagInfo);
        return tagInfo != 0 && mem.U32(tagInfo) == parent;
    }

    // ===== server 00633e60: BG_PlayerWeaponBlockPickupWeapon(ps, weapon) =====
    // The held weapon's blockWeaponPickup, 0 when the weapon is none or not held.
    bool BG_PlayerWeaponBlockPickupWeapon(uint client, uint weapon)
    {
        if (weapon == 0 || (weapon & 0xff) == 0)
            return false;
        for (int i = 0; i < 15; ++i)
        {
            uint held = client + GL.playerState_s.heldWeapons + (uint)(i * GL.PlayerHeldWeapon.Size);
            if (mem.U32(held + GL.PlayerHeldWeapon.weapon) == weapon)
                return mem.U8(held + GL.PlayerHeldWeapon.blockWeaponPickup) != 0;
        }
        return false;
    }

    Vector3 EntAbsCenter(uint ent) => new(
        (mem.F32(ent + EntAbsMax) + mem.F32(ent + EntAbsMin)) * 0.5f,
        (mem.F32(ent + EntAbsMax + 4) + mem.F32(ent + EntAbsMin + 4)) * 0.5f,
        (mem.F32(ent + EntAbsMin + 8) + mem.F32(ent + EntAbsMax + 8)) * 0.5f);

    // ===== t6zm 0086ba50: Player_GetUseList(ent, useList, prevHintEntIndex) (t6mp 0086cf80, server 00634690) =====
    // The usable entities around the eye (CM_AreaEntities of contents 0x200000 within the search box), scored (lower is
    // better) and sorted (MSVC std::sort over compare_use), each with a failed sight trace pushed back by 10000 and not
    // counted. Zombies (t6zm): the search radius max(384, player_throwbackOuterRadius_zm), player_useRadius_zm, the score
    // bias 512, a player overlapping trigger_use_touch / trigger_radius / trigger_box scores -144. Multiplayer: 192 widened
    // by player_MGUseRadius and player_useRadius, the bias 256, only trigger_use_touch overlapped (-256).
    internal int Player_GetUseList(uint ent, Span<UseListEntry> useList, int prevHintEntIndex)
    {
        bool zombies = ZombiesSession;
        float bias = zombies ? 512.0f : 256.0f;                                                 // 00bd751c
        int ignored = 0;
        float throwbackOuterRadius = DvarFloat(zombies ? "player_throwbackOuterRadius_zm" : "player_throwbackOuterRadius");
        float mgUseRadius = DvarFloat("player_MGUseRadius");
        float useRadius = DvarFloat(zombies ? "player_useRadius_zm" : "player_useRadius");
        float searchRadius = zombies ? 384.0f : 192.0f;                                         // 00c257f4
        if (searchRadius - throwbackOuterRadius < 0.0f)
            searchRadius = throwbackOuterRadius;
        if (!zombies)
        {
            if (searchRadius - mgUseRadius < 0.0f) searchRadius = mgUseRadius;
            if (searchRadius - useRadius < 0.0f) searchRadius = useRadius;
        }
        uint client = mem.U32(ent + GE.client);
        Vector3 origin = G_GetPlayerViewOrigin(client);                                         // 0086bae5 006d1bd0
        int mover = mem.I32(client + GL.playerState_s.moverEntityNum);
        // 0086baf7 006d8ba0 entity_is_a_mover(ps.moverEntityNum, level.num_entities), kept in [esp+0x50] for the sight
        // pass and the restore at the end (t6mp 0086d057 6fce70, [esp+0x60]).
        bool onMover = EntityIsAMover(mover);
        int commandTime = mem.I32(client + GL.playerState_s.commandTime);
        Span<float> savedEntOrigin = stackalloc float[3], savedEntAngles = stackalloc float[3];
        Vector3 playerAbsMins, playerAbsMaxs;
        if (onMover)
        {
            // 0086bb0e..0086bc4f (t6mp 0086d06e..0086d1af): everything is carried from the command's time to level.time.
            // A scoped adjuster (constructor 004f55d0, thiscall (mover, commandTime, level.time, &ps.origin, NULL, NULL))
            // saves ps.origin and carries it in place; the player's box is built about the carried origin, then the view
            // origin is carried, then the entity's r.currentOrigin / r.currentAngles are saved and carried together (the
            // full-matrix arm), and the scope's 0059c630 puts ps.origin back (the lock argument is NULL: no 005b8300).
            uint psOriginAddr = client + GL.playerState_s.origin;
            Span<float> savedPsOrigin = stackalloc float[3];
            for (int k = 0; k < 3; ++k)
                savedPsOrigin[k] = mem.F32(psOriginAddr + (uint)k * 4);                         // 004f5603..004f5611
            BG_AdjustPositionForMover(mover, commandTime, level_time, psOriginAddr, 0);         // 004f563a 00655d90
            // playerMins / playerMaxs (00c81c54: -15 -15 0, 15 15 70) about the carried ps.origin (0086bb33..0086bbaa).
            playerAbsMins = new(-15.0f + mem.F32(psOriginAddr), -15.0f + mem.F32(psOriginAddr + 4), 0.0f + mem.F32(psOriginAddr + 8));
            playerAbsMaxs = new(15.0f + mem.F32(psOriginAddr), 15.0f + mem.F32(psOriginAddr + 4), 70.0f + mem.F32(psOriginAddr + 8));
            Span<float> view = [origin.X, origin.Y, origin.Z];
            BG_AdjustPositionForMover(mover, commandTime, level_time, view, Span<float>.Empty); // 0086bbbe 00655d90
            origin = new(view[0], view[1], view[2]);
            for (int k = 0; k < 3; ++k)
            {
                savedEntOrigin[k] = mem.F32(ent + GE.r_currentOrigin + (uint)k * 4);            // 0086bbc3..0086bbee ([esp+0x90])
                savedEntAngles[k] = mem.F32(ent + GE.r_currentAngles + (uint)k * 4);            // 0086bc03..0086bc32 ([esp+0xa0])
            }
            BG_AdjustPositionForMover(mover, commandTime, level_time, ent + GE.r_currentOrigin, ent + GE.r_currentAngles);   // 0086bc3b
            for (int k = 0; k < 3; ++k)
                mem.F32(psOriginAddr + (uint)k * 4) = savedPsOrigin[k];                         // 0086bc4a 0059c630
        }
        else
        {
            // playerMins / playerMaxs (00c81c54: -15 -15 0, 15 15 70) about ps.origin (0086bc51..0086bcbd).
            Vector3 psOrigin = new(mem.F32(client + GL.playerState_s.origin), mem.F32(client + GL.playerState_s.origin + 4),
                mem.F32(client + GL.playerState_s.origin + 8));
            playerAbsMins = new(-15.0f + psOrigin.X, -15.0f + psOrigin.Y, 0.0f + psOrigin.Z);
            playerAbsMaxs = new(15.0f + psOrigin.X, 15.0f + psOrigin.Y, 70.0f + psOrigin.Z);
        }
        T6View.AngleVectors(new(mem.F32(client + GL.playerState_s.viewangles), mem.F32(client + GL.playerState_s.viewangles + 4),
            mem.F32(client + GL.playerState_s.viewangles + 8)), out Vector3 forward, out _, out _);   // 0086bccd 0061cd90
        SV_AreaEntities([origin.X - searchRadius, origin.Y - searchRadius, origin.Z - 96.0f],
            [origin.X + searchRadius, origin.Y + searchRadius, origin.Z + 96.0f], 0x200000, useListAreaScratch_, 0x400);   // 0086bd6b 005d5fe0
        var touch = useListAreaScratch_;
        float throwbackInner = DvarFloat("player_throwbackInnerRadius");
        float perkThrowbackInner = DvarFloat("perk_throwbackInnerRadius");
        float maxGrenadeSpeed = DvarFloat("bg_maxGrenadeIndicatorSpeed");
        float vehicleUseRadius = DvarFloat("vehicle_useRadius");
        ushort trigger_use = scr_const["trigger_use"], trigger_use_touch = scr_const["trigger_use_touch"];
        ushort trigger_radius = scr_const["trigger_radius"], trigger_box = scr_const["trigger_box"];
        ushort trigger_radius_use = scr_const["trigger_radius_use"];
        int count = 0;
        foreach (int number in touch)
        {
            uint touchEnt = T6GameMemory.Ent(number);
            if (touchEnt == ent)
                continue;
            short eType = mem.I16(touchEnt + GE.s_eType);
            if (eType != 3 && (mem.U32(touchEnt + GE.r_contents) & 0x200000) == 0)
                continue;
            Vector3 center = EntAbsCenter(touchEnt);
            Vector3 delta = center - origin;
            float dist = MathF.Sqrt(delta.Y * delta.Y + delta.X * delta.X + delta.Z * delta.Z);
            float len = -dist < 0.0f ? dist : 1.0f;
            float inv = 1.0f / len;
            Vector3 dir = new(delta.X * inv, delta.Y * inv, delta.Z * inv);
            ushort classname = ClassnameOf(touchEnt);
            bool overlap = zombies
                ? classname == trigger_use_touch || classname == trigger_radius || classname == trigger_box
                : classname == trigger_use_touch;
            if (overlap)
            {
                // 0086c508: the player's box overlaps the trigger's absolute bounds.
                if (mem.F32(touchEnt + EntAbsMin) > playerAbsMaxs.X || playerAbsMins.X > mem.F32(touchEnt + EntAbsMax) ||
                    mem.F32(touchEnt + EntAbsMin + 4) > playerAbsMaxs.Y || playerAbsMins.Y > mem.F32(touchEnt + EntAbsMax + 4) ||
                    mem.F32(touchEnt + EntAbsMin + 8) > playerAbsMaxs.Z || playerAbsMins.Z > mem.F32(touchEnt + EntAbsMax + 8))
                    continue;
                if (zombies && (classname == trigger_radius || classname == trigger_box))
                {
                    if (mem.I32(touchEnt + GL.entityState_s.un3) <= 0)
                        continue;
                    if (mem.U8(touchEnt + 0x23d) != 0 && 0.76f > forward.Y * dir.Y + forward.X * dir.X + forward.Z * dir.Z)
                        continue;
                }
                if (!SV_EntityContact([playerAbsMins.X, playerAbsMins.Y, playerAbsMins.Z], [playerAbsMaxs.X, playerAbsMaxs.Y, playerAbsMaxs.Z], touchEnt))
                    continue;
                useList[count].Score = zombies ? -144.0f : -256.0f;                             // 00c160a4
                useList[count].Ent = touchEnt;
                ++count;
                continue;
            }
            if (eType == 4)
            {
                // 0086bf18: a grenade the player can throw back.
                if (mem.I32(client + GL.playerState_s.waterlevel) >= 4 ||
                    (zombies && (mem.U32(client + GL.playerState_s.weapFlags) & 0x100) != 0))
                    continue;
                if (!WeaponDefs.Def(mem.U32(touchEnt + GL.entityState_s.weapon)).bThrowBack)
                    continue;
                if (mem.U32(touchEnt + GE.s_lerp + 0x5c) != 0)                                  // s.lerp.u.turret.ownerNum (+0x60)
                    continue;
                ushort parent = mem.U16(touchEnt + GL.gentity_t.parent);
                if (parent == 0)
                    continue;
                uint owner = T6GameMemory.Ent(parent - 1);
                if (OnSameTeam(owner, ent) && mem.I32(client + GCH.ClientStateTeam) != 0 &&
                    mem.U8(owner + GE.s_clientNum) != mem.U8(ent + GE.s_clientNum) && DvarIntOrZero("bg_friendlyFire") == 0)
                    continue;
                if (mem.U32(touchEnt + GL.gentity_t.tagInfo) != 0 ||
                    MathF.Abs(mem.F32(touchEnt + GE.r_currentOrigin + 8) - mem.F32(ent + GE.r_currentOrigin + 8)) > 54.0f)
                    continue;
                if (prevHintEntIndex != mem.I32(touchEnt + GE.s_number))
                {
                    float inner = PlayerHasPerk(LoadPlayerState(ent), 0x2e) ? perkThrowbackInner : throwbackInner;
                    float dx = mem.F32(ent + GE.r_currentOrigin) - mem.F32(touchEnt + GE.r_currentOrigin);
                    float dy = mem.F32(ent + GE.r_currentOrigin + 4) - mem.F32(touchEnt + GE.r_currentOrigin + 4);
                    if (dy * dy + dx * dx > inner * inner)
                        continue;
                }
                // VectorLengthSquared (004fe6c0) and the square of the speed are x87 (53-bit) values.
                double tx = mem.F32(touchEnt + GE.s_pos + 0x18), ty = mem.F32(touchEnt + GE.s_pos + 0x1c), tz = mem.F32(touchEnt + GE.s_pos + 0x20);
                if (ty * ty + tx * tx + tz * tz > (double)maxGrenadeSpeed * maxGrenadeSpeed)
                    continue;
            }
            eType = mem.I16(touchEnt + GE.s_eType);
            float radius = eType switch { 4 => throwbackOuterRadius, 0xb => mgUseRadius, 0xe => vehicleUseRadius, _ => useRadius };
            if (dist > radius)
                continue;
            float dot = forward.Y * dir.Y + forward.X * dir.X + forward.Z * dir.Z;
            if ((classname == trigger_use || classname == trigger_radius || classname == trigger_box || classname == trigger_radius_use) &&
                mem.U8(touchEnt + 0x23d) != 0 && 0.76f > dot)
                continue;
            if (classname == trigger_radius || classname == trigger_box || classname == trigger_radius_use)
            {
                // 0086c255: the trigger's team, then the player within its bounds grown to a cube in height (00547f00).
                if (uselist_skip_team(touchEnt, ClientInfoTeam(mem.I32(client + GL.playerState_s.clientNum))))
                    continue;
                Vector3 vMins = ReadVector(touchEnt + GE.r_currentOrigin) + ReadVector(touchEnt + GE.r_mins);
                Vector3 vMaxs = ReadVector(touchEnt + GE.r_currentOrigin) + ReadVector(touchEnt + GE.r_maxs);
                GrowBoundsToCube(ref vMins, ref vMaxs);
                if (!SV_EntityContact([vMins.X, vMins.Y, vMins.Z], [vMaxs.X, vMaxs.Y, vMaxs.Z], ent))
                    continue;
            }
            float score = (1.0f - (dot + 1.0f) * 0.5f) * bias;
            useList[count].Score = score;
            if ((mem.U32(touchEnt + GE.flags) & 0x200) != 0)
            {
                useList[count].Score = score - bias * 0.55f;                                    // 00be9b58
                if (G_EntIsLinkedTo(touchEnt, ent))
                    useList[count].Score += 10000.0f;
            }
            else
            {
                if (mem.I16(touchEnt + GE.s_eType) == 4) useList[count].Score = score - bias * 2.0f;
                if (mem.I16(touchEnt + GE.s_eType) == 0xe) useList[count].Score -= bias * 2.0f;
                if ((classname == trigger_radius || classname == trigger_box || classname == trigger_radius_use) &&
                    mem.I32(touchEnt + GL.entityState_s.un3) > 0)
                    useList[count].Score -= bias * 1.5f;
                else if (classname == trigger_use || classname == trigger_radius || classname == trigger_box)
                    useList[count].Score -= bias;
                if (mem.I16(touchEnt + GE.s_eType) == 6) useList[count].Score -= bias * 0.75f;
            }
            if (mem.I16(touchEnt + GE.s_eType) == 0xb)
            {
                if (G_IsTurretUsable(touchEnt, ent)) useList[count].Score -= bias * 0.5f;
                else useList[count].Score += 10000.0f;
            }
            if (mem.I16(touchEnt + GE.s_eType) == 3 &&
                (!ItemCanBeGrabbed(touchEnt, ent, touched: false) ||
                 BG_PlayerWeaponBlockPickupWeapon(client, mem.U32(client + GL.playerState_s.weapon))))
            {
                useList[count].Score += 10000.0f;
                ++ignored;
            }
            useList[count].Score = dist + useList[count].Score;
            useList[count].Ent = touchEnt;
            ++count;
        }
        MsvcSort.Sort(useList, 0, count, count, new UseListLess());                             // 0086c61f 004893d0
        count -= ignored;
        ignored = 0;
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        for (int i = 0; i < count; ++i)
        {
            uint touchEnt = useList[i].Ent;
            ushort classname = ClassnameOf(touchEnt);
            if (classname == trigger_use_touch || classname == trigger_radius || classname == trigger_box)
                continue;
            Vector3 target = EntAbsCenter(touchEnt);
            if (onMover)
            {
                // 0086c71a..0086c747 (t6mp 0086dbba..0086dbe7): the sight point is carried from the command's time to level.time.
                Span<float> point = [target.X, target.Y, target.Z];
                BG_AdjustPositionForMover(mover, commandTime, level_time, point, Span<float>.Empty);   // 0086c73a 00655d90
                target = new(point[0], point[1], point[2]);
            }
            short eType = mem.I16(touchEnt + GE.s_eType);
            if (eType == 0xe)
                target.Z = mem.F32(touchEnt + GE.r_maxs + 8) * 0.5f + target.Z;
            // 0086c76c..0086c789 (t6mp 0086dc0c..0086dc29): a turret is sighted at its tag_aim (scr_const 0x24bb572, index
            // 117). G_DObjGetWorldTagPos (t6zm 006698b0 = t6mp 0062c2a0, byte twins) leaves the point as it was when the
            // turret's DObj has no such bone; its result is ignored.
            if (eType == 0xb && G_DObjGetWorldTagPos(touchEnt, scr_const["tag_aim"], out Vector3 tagAim))
                target = tagAim;
            short other = mem.I16(touchEnt + GL.entityState_s.otherEntityNum);
            int pass1 = classname == trigger_radius_use && other != 0x3ff ? other : mem.I32(touchEnt + GE.s_number);
            int hit = -1;
            if (!SV_SightTracePoint(ref hit, [origin.X, origin.Y, origin.Z], [target.X, target.Y, target.Z],
                    new SightContext(0x11, clientNum, pass1, StaticModels: false, Locational: false)))
            {
                ++ignored;
                useList[i].Score += 10000.0f;
            }
        }
        MsvcSort.Sort(useList, 0, count, count, new UseListLess());                             // 0086c81d
        if (onMover)
        {
            // 0086c829..0086c88c (t6mp 0086dcc6..0086dd23): the entity's r.currentOrigin / r.currentAngles are put back
            // (never relinked: the carried pose only lived in memory for this query).
            for (int k = 0; k < 3; ++k)
            {
                mem.F32(ent + GE.r_currentOrigin + (uint)k * 4) = savedEntOrigin[k];
                mem.F32(ent + GE.r_currentAngles + (uint)k * 4) = savedEntAngles[k];
            }
        }
        return count - ignored;
    }

    Vector3 ReadVector(uint address) => new(mem.F32(address), mem.F32(address + 4), mem.F32(address + 8));

    // level_bgs.clientinfo[clientNum].team (+0x2c; t6zm 02321734 = clientinfo 02321708 + 0x2c, stride 0x808).
    int ClientInfoTeam(int clientNum) => mem.I32(ClientInfo(clientNum) + 0x2c);

    // ===== t6zm 00547f00: the bounds grown in height to their larger horizontal size =====
    static void GrowBoundsToCube(ref Vector3 mins, ref Vector3 maxs)
    {
        float sizeX = maxs.X - mins.X, sizeY = maxs.Y - mins.Y, sizeZ = maxs.Z - mins.Z;
        float size = sizeX - sizeY >= 0.0f ? sizeX : sizeY;
        if (size > sizeZ)
        {
            float grow = (size - sizeZ) * 0.5f;
            mins.Z -= grow;
            maxs.Z = grow + maxs.Z;
        }
    }

    readonly List<int> useListAreaScratch_ = [];
    readonly UseListEntry[] cursorHintUseList_ = new UseListEntry[0x3ff];

    // ===== t6zm 005f9020: Player_UpdateCursorHints(ent) (server 00635b80) =====
    // cursorHint = 0 (the throwback fuse 0 without a throwback grenade). For a living player that is not active (on a
    // turret: the turret's drop hint), not in a blocking state, not near a used turret and not mounted / on a mount /
    // in last stand (pm_type 7: cursorHintEntIndex 0x3ff), the first usable entity of the use list sets the hint: a
    // trigger (by team, perk, single user) its hint string type (7 with a weapon), an item its item hint, a grenade 7 with
    // its remaining fuse, a script mover its hint string (team / perk alternatives), a usable turret 7 with the weapon's
    // use hint, a vehicle its use hint. The hinted entity's flags gain 0x200000. A first entry without a hint sets no hint
    // (cursorHintEntIndex 0x3ff); no usable entity leaves cursorHintEntIndex as it was.
    internal void Player_UpdateCursorHints(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        mem.I32(client + GL.playerState_s.cursorHint) = 0;
        if (mem.I32(client + GL.playerState_s.throwBackGrenadeOwner) == 0x3ff)                   // 005f9043 0052ac30
            mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) = 0;
        if (mem.I32(ent + GE.health) <= 0)
            return;
        if (mem.U8(ent + GL.gentity_t.active) != 0)
        {
            if ((mem.U32(client + GL.playerState_s.eFlags) & 0x300) != 0)
                Player_SetTurretDropHint(ent);                                                  // 005f9078 0086b8f0
            return;
        }
        uint pmFlags = mem.U32(client + GL.playerState_s.pm_flags);
        uint eFlags2 = mem.U32(client + GL.playerState_s.eFlags2);
        int weaponstate = mem.I32(client + GL.playerState_s.weaponstate);
        if ((pmFlags & 0xc) != 0 || (pmFlags & 0x208000) != 0 || (eFlags2 & 0x10000000) != 0 ||
            (mem.U32(client + GL.playerState_s.weapFlags) & 0x200000) != 0 || (eFlags2 & 0x10) != 0 ||
            weaponstate is >= 0x16 and <= 0x1b)
            return;
        // 005f90e4..005f9117: a used turret nearby only matters with pm_type 7 (last stand).
        bool turretNearby = Player_IsPlayerUsingTurretNearby(ent);
        if ((!turretNearby && (mem.U8(client + GL.playerState_s.mountAvailable) != 0 ||
                mem.I32(client + GL.playerState_s.weaponstate) is 0x2c or 0x2d or 0x2e)) ||
            mem.I32(client + GL.playerState_s.pm_type) == 7)
        {
            mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
            return;
        }
        if ((mem.U32(client + GL.playerState_s.weapFlags) & 0x1000000) != 0)
            return;
        int selection = mem.I32(client + GL.playerState_s.locationSelectionInfo);
        if ((selection & 0xf) < 0xf && selection != 0)
            return;
        if ((mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0 ||
            (mem.U32(client + (uint)GC.AfterSess(GL.gclient_t.flags)) & 0x1c) != 0)
            return;
        Span<UseListEntry> useList = cursorHintUseList_;
        int count = Player_GetUseList(ent, useList, mem.I32(client + GL.playerState_s.cursorHintEntIndex));   // 005f9185
        if (count == 0)
            return;
        int clientNum = mem.I32(client + GL.playerState_s.clientNum);
        // The hint (ebx), its string ([esp+0xc]) and weapon ([esp+0x14]) carry over the entries the loop skips.
        int hint = 0, hintString = -1;
        uint hintWeapon = 0;
        for (int i = 0; i < count; ++i)
        {
            uint use = useList[i].Ent;
            if ((mem.U32(use + GL.entityState_s.clientMask + (uint)((clientNum >> 5) * 4)) & (1u << (clientNum & 0x1f))) != 0)
                continue;
            switch (mem.I16(use + GE.s_eType))
            {
                case 0:
                {
                    ushort classname = ClassnameOf(use);
                    if (classname == scr_const["trigger_use"] || classname == scr_const["trigger_use_touch"] ||
                        classname == scr_const["trigger_radius"] || classname == scr_const["trigger_box"] ||
                        classname == scr_const["trigger_radius_use"])
                    {
                        if (mem.U8(use + GL.gentity_t.team) != 0 &&
                            trigger_skip_team(use, mem.I32(client + GCH.ClientStateTeam)))
                            continue;
                        byte perk = mem.U8(use + 0x23c);
                        if (perk != 0x3f && !PlayerHasPerk(LoadPlayerState(ent), perk))
                            continue;
                        if (perk == 10 && (mem.U32(client + GL.playerState_s.otherFlags) & 0x40) != 0)
                            continue;
                        int singleUser = mem.I32(use + 0x238);                  // +0x238: the one client that may use it
                        if (singleUser != 0x3ff && singleUser != clientNum)
                            continue;
                        int typeHint = mem.I32(use + GL.entityState_s.un3);
                        hint = typeHint;
                        uint weapon = mem.U32(use + GL.entityState_s.weapon);
                        if ((weapon & 0xff) != 0)                                               // 005f92ba 00614270 isWeaponNone
                        {
                            if ((mem.U8(use + GE.r_svFlags) & 1) != 0)
                                hintWeapon = weapon & 0xff;
                            hint = 7;
                        }
                        byte stringIndex = mem.U8(use + GL.entityState_s.un1);
                        if (typeHint != 0 && stringIndex != 0xff)
                            hintString = stringIndex;
                    }
                    break;
                }
                case 3:
                    if ((mem.U32(use + GE.s_lerp + GL.LerpEntityState.eFlags2) & 0x800000) != 0)
                        continue;
                    hint = Player_GetItemCursorHint(client, use);
                    if (hint == 0)
                        continue;
                    break;
                case 4:
                    hint = 7;
                    mem.I32(client + GL.playerState_s.throwBackGrenadeTimeLeft) = mem.I32(use + GE.nextthink) - level_time;
                    SetCursorHint(client, use, hint, hintString, hintWeapon);
                    return;
                case 6:
                {
                    // 005f93f6: the mover's hint type, its string, then the team (un2.hardline.team) and perk alternatives.
                    hint = mem.I32(use + GL.entityState_s.un3);
                    if (hint == 0)
                        break;
                    byte stringIndex = mem.U8(use + GL.entityState_s.un1);
                    if (stringIndex != 0xff)
                        hintString = stringIndex;
                    int team = mem.U8(use + GL.entityState_s.un2);
                    if (team != 0 && team != mem.I32(client + GCH.ClientStateTeam))
                    {
                        hint = 0;
                        hintString = -1;
                        continue;
                    }
                    byte perk = mem.U8(use + GL.entityState_s.un2 + 1);
                    if (perk != 0 && PlayerHasPerk(LoadPlayerState(ent), perk))
                        hintString = mem.U8(use + GL.entityState_s.un2 + 2);
                    break;
                }
                case 0xb:
                {
                    if (!G_IsTurretUsable(use, ent))
                        continue;
                    hint = 7;
                    var z = Database.Memory;
                    uint def = z.U32(WeaponRegistry.bg_weaponVariantDefs[mem.U32(use + GL.entityState_s.weapon) & 0xff] + WV.weapDef);
                    if (z.U8(z.U32(def + WD.szUseHintString)) != 0)
                        hintString = z.I32(def + WD.iUseHintStringIndex);
                    SetCursorHint(client, use, hint, hintString, hintWeapon);
                    return;
                }
                case 0xe:
                {
                    int vehHint = VEH_IsUsable(use, ent);                                       // t6zm 004f7f70 / server 006154e0
                    if (vehHint != -1)
                    {
                        hint = 1;
                        hintString = vehHint;
                        if (mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.disallowVehicleUsage)) == 0)
                        {
                            SetCursorHint(client, use, hint, hintString, hintWeapon);
                            return;
                        }
                        mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
                        mem.I32(client + GL.playerState_s.cursorHint) = 1;
                        mem.I32(client + GL.playerState_s.cursorHintString) = vehHint;
                    }
                    continue;
                }
                default:
                    continue;
            }
            if (hint == 0)
            {
                mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
                return;
            }
            SetCursorHint(client, use, hint, hintString, hintWeapon);
            return;
        }
    }

    // 005f934f: the hinted entity, its weapon, the hint and its string; the entity's flags gain 0x200000.
    void SetCursorHint(uint client, uint use, int hint, int hintString, uint hintWeapon)
    {
        mem.I32(client + GL.playerState_s.cursorHintEntIndex) = mem.I32(use + GE.s_number);
        mem.U32(client + GL.playerState_s.cursorHintWeapon) = hintWeapon;
        mem.U32(use + GE.flags) |= 0x200000;
        mem.I32(client + GL.playerState_s.cursorHint) = hint;
        mem.I32(client + GL.playerState_s.cursorHintString) = hintString;
    }

    // ===== t6zm 0086b880: Player_GetItemCursorHint(client, eax = item) (server 00635a90) =====
    // 0 when the player holds the item's weapon, or when the player's weapon is neither a primary (0) nor an alt mode (3)
    // while the item's is one and two primaries are held (BG_PlayerWeaponCountPrimaryTypes 006c59a0); else 7.
    int Player_GetItemCursorHint(uint client, uint item)
    {
        uint weapon = mem.U32(item + GL.entityState_s.weapon);
        int target = WeaponDefs.Def(weapon).inventoryType;
        int current = WeaponDefs.Def(mem.U32(client + GL.playerState_s.weapon)).inventoryType;
        var ps = LoadPlayerState(T6GameMemory.Ent(mem.I32(client + GL.playerState_s.clientNum)));
        if (T6BgWeaponsPs.PlayerHasWeapon(ps, weapon))                                          // 0086b8a6 005e01c0
            return 0;
        if (current is not (0 or 3) && target is 0 or 3 && BG_PlayerWeaponCountPrimaryTypes(client) >= 2)
            return 0;
        return 7;
    }

    // ===== t6zm 006c59a0: BG_PlayerWeaponCountPrimaryTypes(ps): held weapons (15) of inventory type 0 that are not carried
    // killstreak weapons =====
    int BG_PlayerWeaponCountPrimaryTypes(uint client)
    {
        int count = 0;
        for (int i = 0; i < 15; ++i)
        {
            uint weapon = mem.U32(client + GL.playerState_s.heldWeapons + (uint)(i * GL.PlayerHeldWeapon.Size) + GL.PlayerHeldWeapon.weapon);
            if ((weapon & 0xff) == 0)
                continue;
            var def = WeaponDefs.Def(weapon);
            if (def.inventoryType == 0 && !def.bIsCarriedKillstreakWeapon)
                ++count;
        }
        return count;
    }

    // ===== t6zm 0086b8f0: Player_SetTurretDropHint(eax = ent) (server 00635b10) =====
    // The used turret's weapon with a drop hint string: hint 7 on no entity, the drop hint string index.
    void Player_SetTurretDropHint(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        uint turret = T6GameMemory.Ent(mem.I16(client + GL.playerState_s.viewlocked_entNum));
        var z = Database.Memory;
        uint def = z.U32(WeaponRegistry.bg_weaponVariantDefs[mem.U32(turret + GL.entityState_s.weapon) & 0xff] + WV.weapDef);
        if (z.U8(z.U32(def + WD.dropHintString)) == 0)
            return;
        mem.I32(client + GL.playerState_s.cursorHintEntIndex) = 0x3ff;
        mem.I32(client + GL.playerState_s.cursorHint) = 7;
        mem.I32(client + GL.playerState_s.cursorHintString) = z.I32(def + WD.dropHintStringIndex);
    }

    // ===== t6zm 004f7f70 (t6mp 00448150, server 006154e0): VEH_IsUsable(ent, player) =====
    // Returns the hint-string index for a vehicle the player can enter (or mantle when an enemy vehicle has flags & 0x10),
    // or -1 when the vehicle is not usable by this player.
    int VEH_IsUsable(uint ent, uint player)
    {
        uint client = mem.U32(player + GE.client);
        if (client == 0 || (mem.U32(client + GL.playerState_s.eFlags) & 0x4000) != 0 ||
            mem.U16(player + GE.r_ownerNum) != 0 || mem.I32(ent + GE.health) <= 0 ||
            (mem.U32(ent + GE.r_contents) & 0x200000) == 0)
            return -1;
        uint veh = VehicleOf(ent);
        if (veh == 0)
            return -1;
        byte playerTeam = mem.U8(player + GL.gentity_t.team);
        if ((mem.U32(veh + VH.flags) & 0x10) == 0 || (playerTeam != 0 && mem.U8(ent + GL.gentity_t.team) == playerTeam))
        {
            if (VEH_ShouldEjectOccupants(ent))
                return -1;
            int playerClientTeam = mem.I32(client + GCH.ClientStateTeam);
            for (int seat = 0; seat < VehicleSeatCount; ++seat)
            {
                uint occ = VEH_GetSeatOccupantEntity(veh, seat);
                if (occ != 0)
                {
                    uint occClient = mem.U32(occ + GE.client);
                    if (occClient != 0)
                    {
                        int occTeam = mem.I32(occClient + GCH.ClientStateTeam);
                        if (occTeam == 0 || occTeam != playerClientTeam)
                            return -1;
                    }
                }
            }
            uint originAddr = player + GE.r_currentOrigin;
            float savedX = mem.F32(originAddr), savedY = mem.F32(originAddr + 4), savedZ = mem.F32(originAddr + 8);
            BG_AdjustPositionForMover(mem.I32(client + GL.playerState_s.moverEntityNum),
                mem.I32(client + GL.playerState_s.commandTime), level_time, originAddr, 0);
            int seatToEnter = VEH_GetSeatToEnter(ent, player);
            mem.F32(originAddr) = savedX;
            mem.F32(originAddr + 4) = savedY;
            mem.F32(originAddr + 8) = savedZ;
            if (seatToEnter == -1)
                return -1;
            if (mem.I32(client + (uint)GC.AfterSess(GL.gclient_t.disallowVehicleUsage)) != 0)
            {
                G_HintStringIndex("GAME_CANNOTUSEVEHICLE", out int disallowIdx);
                return disallowIdx;
            }
            var z = Database.Memory;
            if (seatToEnter == 0)
            {
                uint weapDef = z.U32(WeaponRegistry.bg_weaponVariantDefs[mem.U32(ent + GL.entityState_s.weapon) & 0xff] + WV.weapDef);
                if (z.U8(z.U32(weapDef + WD.szUseHintString)) != 0)
                    return z.I32(weapDef + WD.iUseHintStringIndex);
            }
            else if ((uint)(seatToEnter - 1) < 4u)
            {
                uint vdef = VehDefOf(veh);
                uint gunnerWeap = (uint)(z.U16(vdef + VD.gunnerWeaponIndex + (uint)(seatToEnter - 1) * 2) & 0xff);
                uint weapDef = z.U32(WeaponRegistry.bg_weaponVariantDefs[gunnerWeap] + WV.weapDef);
                if (z.U8(z.U32(weapDef + WD.szUseHintString)) == 0)
                {
                    G_HintStringIndex("PLATFORM_USEVEHICLEGUNNER", out int gunnerIdx);
                    return gunnerIdx;
                }
                return z.I32(weapDef + WD.iUseHintStringIndex);
            }
            else if ((uint)(seatToEnter - 5) < 6u)
            {
                G_HintStringIndex("PLATFORM_RIDEVEHICLE", out int rideIdx);
                return rideIdx;
            }
            G_HintStringIndex("PLATFORM_USEVEHICLE", out int useIdx);
            return useIdx;
        }
        if (VEH_GetPlayerMantlePoint(ent, player) != 4)                                         // MANTLE_ANGLE_MAX
        {
            G_HintStringIndex("PLATFORM_MANTLEVEHICLE", out int mantleIdx);
            return mantleIdx;
        }
        return -1;
    }

    // ===== server 0060bef0: VEH_ShouldEjectOccupants(ent) =====
    // Checks nitrousVehicle->m_phys_user_data->body orientation/velocity; false while nitrous rigid-body physics is absent.
    bool VEH_ShouldEjectOccupants(uint ent) => false;

    // ===== server 00615140: VEH_GetSeatToEnter(ent, player) =====
    // Picks the seat to enter: with vehLocationalVehicleSeatEntry, the closest free present seat within its entry point
    // radius; otherwise the first free present seat if the player is within any entry point's radius.
    int VEH_GetSeatToEnter(uint ent, uint player)
    {
        if (mem.F32(player + GE.r_currentOrigin + 8) > mem.F32(ent + GE.r_currentOrigin + 8) + mem.F32(ent + GE.r_maxs + 8))
            return -1;
        uint veh = VehicleOf(ent);
        if (veh == 0)
            return -1;
        uint def = VehDefOf(veh);
        var z = Database.Memory;
        bool locational = DvarBoolOrFalse("vehLocationalVehicleSeatEntry");
        int bestSeat = -1;
        float bestDistSq = 40000.0f;                                                            // 0x471c4000
        if (!locational)
        {
            for (int seat = 0; seat < VehicleSeatCount; ++seat)
            {
                if (VEH_IsSeatPresent(ent, seat, def) && mem.I32(veh + VH.seats + (uint)seat * 4) == T6GameMemory.ENTITYNUM_NONE)
                {
                    bestSeat = seat;
                    break;
                }
            }
            if (bestSeat < 0)
                return -1;
        }
        bool found = false;
        float px = mem.F32(player + GE.r_currentOrigin), py = mem.F32(player + GE.r_currentOrigin + 4);
        uint entryBase = veh + VH.boneIndex + GL.VehicleTags.entryPoints;
        for (int i = 0; i < 5; ++i)
        {
            int bone = mem.I32(entryBase + (uint)i * 4);
            if (bone < 0)
                continue;
            G_DObjGetWorldBoneIndexPos(ent, bone, out Vector3 bonePos);
            float dx = px - bonePos.X, dy = py - bonePos.Y;
            float distSq = dy * dy + dx * dx;
            float radius = z.F32(def + VD.entryPointRadius + (uint)i * 4);
            if (distSq < bestDistSq && distSq < radius * radius)
            {
                if (!locational)
                {
                    found = true;
                }
                else if (VEH_IsSeatPresent(ent, i, def) && mem.I32(veh + VH.seats + (uint)i * 4) == T6GameMemory.ENTITYNUM_NONE)
                {
                    bestDistSq = distSq;
                    bestSeat = i;
                    found = true;
                }
            }
        }
        return found ? bestSeat : -1;
    }

    // ===== server 00615300: VEH_GetPlayerMantlePoint(ent, player) =====
    // Classifies the player's direction from the vehicle against VehicleDef::mantleAngles[0..3] (front/back/left/right; 4 = none).
    int VEH_GetPlayerMantlePoint(uint ent, uint player)
    {
        uint def = VehDefOf(VehicleOf(ent));
        var z = Database.Memory;
        Span<float> angles = [mem.F32(ent + GE.r_currentAngles), mem.F32(ent + GE.r_currentAngles + 4), mem.F32(ent + GE.r_currentAngles + 8)];
        Span<float> axis = stackalloc float[9];
        GscBuiltinsCommon.AnglesToAxis(angles, axis);
        float dx = mem.F32(player + GE.r_currentOrigin) - mem.F32(ent + GE.r_currentOrigin);
        float dy = mem.F32(player + GE.r_currentOrigin + 4) - mem.F32(ent + GE.r_currentOrigin + 4);
        float dz = mem.F32(player + GE.r_currentOrigin + 8) - mem.F32(ent + GE.r_currentOrigin + 8);
        float len = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        if (-len >= 0.0f)
            len = 1.0f;
        float inv = 1.0f / len;
        float dotFwd = Math.Clamp(axis[0] * dx * inv + axis[1] * dy * inv + axis[2] * dz * inv, -1.0f, 1.0f);
        float dotLeft = Math.Clamp(axis[3] * dx * inv + axis[4] * dy * inv + axis[5] * dz * inv, -1.0f, 1.0f);
        if (dotFwd > z.F32(def + VD.mantleAngles))
            return 0;                                                                           // MANTLE_ANGLE_FRONT
        if (-dotFwd > z.F32(def + VD.mantleAngles + 4))
            return 1;                                                                           // MANTLE_ANGLE_BACK
        if (-dotLeft > z.F32(def + VD.mantleAngles + 12))
            return 3;                                                                           // MANTLE_ANGLE_RIGHT
        if (dotLeft > z.F32(def + VD.mantleAngles + 8))
            return 2;                                                                           // MANTLE_ANGLE_LEFT
        return 4;                                                                               // MANTLE_ANGLE_MAX
    }
}
