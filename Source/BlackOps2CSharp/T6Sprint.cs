namespace T6.Game;

/// <summary>
/// The sprint state machine, checked against the recovered server sources and the retail dedicated server
/// (Retail/CoDMPServer_s_PC.exe; addresses from its .map).
/// </summary>
internal static class T6Sprint
{
    /// <summary>__real@44390000 (0x00b86430): BG_GetMaxSprintTime's value while eFlags 0x4000 (vehicle) is set.</summary>
    internal const float VehicleMaxSprintTime = 740.0f;
    /// <summary>The minimum sprint budget PM_UpdateSprint needs before it starts a sprint
    /// (comiss against 0x00aba2a8 = 1000.0 at 0x00847b5b).</summary>
    internal const float MinimumSprintLeft = 1000.0f;

    // PM_UpdateSprint (server 0x00847970; source_part100.cpp:1134).
    internal static void Update(T6Pmove pm, IT6PmoveHooks hooks)
    {
        T6PlayerState ps = pm.Ps;
        T6UserCmd cmd = pm.Cmd;
        if (ps.SprintState.SprintButtonUpRequired != 0 && ((cmd.ButtonBits0 >> 0x1e) & 1) == 0 &&
            (ps.PmFlags & T6PmFlags.WeaponFrozen2) == 0)
            ps.SprintState.SprintButtonUpRequired = 0;

        if (ps.PmType == (int)T6PmType.Normal || ps.PmType == (int)T6PmType.NormalLinked)
        {
            if (ps.Weaponstate < 0x38 || 0x3a < ps.Weaponstate)
            {
                if (0 < GetMaxSprintTime(ps, pm, hooks))
                {
                    if ((ps.PmFlags & T6PmFlags.Sprint) != 0)
                    {
                        if (!T6MoveWeapons.HasPerk(ps, 0x3e, hooks) &&
                            ps.SprintState.SprintStartMaxLength <= cmd.ServerTime - ps.SprintState.LastSprintStart)
                        {
                            End(ps, pm);
                            ps.SprintState.SprintDelay = 1;
                            return;
                        }
                        if (!EndingButtons(pm, hooks))
                            return;
                        if ((ps.PmFlags & T6PmFlags.Sprint) != 0)
                            End(ps, pm);
                        if (((cmd.ButtonBits0 >> 0x15) & 1) == 0)
                            return;
                        ps.SprintState.LastSprintEnd += 800;
                        return;
                    }
                    if (ps.SprintState.SprintDelay != 0 &&
                        cmd.ServerTime - ps.SprintState.LastSprintEnd < ps.SprintState.SprintCooldown)
                        return;
                    if (((cmd.ButtonBits0 >> 0x1e) & 1) == 0)
                        return;
                    if ((ps.PmFlags & T6PmFlags.SprintBlock) != 0)
                        return;
                    if (ps.SprintState.SprintButtonUpRequired != 0)
                        return;
                    if (StartInterferingButtons(ps, cmd.Forwardmove, cmd.ButtonBits0, pm, hooks))
                        return;
                    if (!hooks.CanCrouch(pm))
                        return;
                    if (!hooks.CanStand(pm))
                        return;
                    int sprintLeft = GetSprintLeft(ps, cmd.ServerTime, pm, hooks);
                    if ((float)sprintLeft <= MinimumSprintLeft)
                        return;
                    ps.SprintState.SprintStartMaxLength = sprintLeft;
                    ps.SprintState.LastSprintStart = cmd.ServerTime;
                    ps.PmFlags |= T6PmFlags.Sprint;
                    return;
                }
            }
        }
        // The three inlined PM_EndSprint tails (source_part100.cpp:1216-1246): each clears an active sprint and
        // sets sprintButtonUpRequired while +sprint is still held.
        if ((ps.PmFlags & T6PmFlags.Sprint) == 0)
            return;
        ps.SprintState.SprintDelay = 0;
        ps.SprintState.LastSprintEnd = cmd.ServerTime;
        ps.PmFlags &= 0xffff7fff;
        if (((cmd.ButtonBits0 >> 0x1e) & 1) != 0)
            ps.SprintState.SprintButtonUpRequired = 1;
    }

    // PM_EndSprint (server 0x008471e0; source_part99.cpp:1053).
    internal static void End(T6PlayerState ps, T6Pmove pm)
    {
        ps.SprintState.SprintDelay = 0;
        ps.SprintState.LastSprintEnd = pm.Cmd.ServerTime;
        ps.PmFlags &= 0xffff7fff;
        if (((pm.Cmd.ButtonBits0 >> 0x1e) & 1) != 0)
            ps.SprintState.SprintButtonUpRequired = 1;
    }

    // BG_GetMaxSprintTime (server 0x00844e50; bg_misc.obj source.cpp:823).
    internal static int GetMaxSprintTime(T6PlayerState ps, T6Pmove pm, IT6PmoveHooks hooks)
    {
        float time = (ps.EFlags & 0x4000) != 0
            ? VehicleMaxSprintTime
            : (float)ps.SprintState.SprintDuration * hooks.WeaponDef(ps.WeaponData).SprintDurationScale;
        if (((ps.Perks1 >> 5) & 1) != 0 ||
            T6MoveWeapons.WeaponHasPerk(T6MoveWeapons.ViewmodelWeapon(ps, hooks), 0x25, hooks))
            time *= pm.Dvars.PerkSprintMultiplier;
        int result = T6PmoveMath.Cvttss2si(time);
        return result > 0x3fff ? 0x3fff : result;
    }

    // PM_GetSprintLeft (server 0x008470e0; bg_pmove.obj source.cpp:275).
    internal static int GetSprintLeft(T6PlayerState ps, int gametime, T6Pmove pm, IT6PmoveHooks hooks)
    {
        int maxSprint = GetMaxSprintTime(ps, pm, hooks);
        int left = maxSprint;
        if (((ps.Perks1 >> 0x1e) & 1) == 0 &&
            !T6MoveWeapons.WeaponHasPerk(T6MoveWeapons.ViewmodelWeapon(ps, hooks), 0x3e, hooks) &&
            ps.SprintState.LastSprintStart != 0)
        {
            int start = ps.SprintState.LastSprintStart;
            if (ps.SprintState.LastSprintEnd < start)
                left = unchecked(ps.SprintState.SprintStartMaxLength - gametime + start);
            else
            {
                int remaining = ps.SprintState.SprintDelay == 0
                    ? unchecked(ps.SprintState.SprintStartMaxLength + ps.SprintState.LastSprintEnd * -2)
                    : unchecked(ps.SprintState.LastSprintEnd * -2 - ps.SprintState.SprintCooldown +
                                ps.SprintState.SprintStartMaxLength);
                left = unchecked(remaining + start + gametime);
            }
        }
        if (left < 0)
            left = 0;
        if (maxSprint < left)
            left = maxSprint;
        return left;
    }

    // PM_SprintEndingButtons (server 0x00847520; source_part100.cpp:543).
    internal static bool EndingButtons(T6Pmove pm, IT6PmoveHooks hooks)
    {
        T6PlayerState ps = pm.Ps;
        if (1 < ps.Waterlevel || (ps.PmFlags & 0x10018) != 0 ||
            pm.Cmd.Forwardmove <= pm.Dvars.PlayerSprintForwardMinimum)
            return true;
        uint buttons = pm.Cmd.ButtonBits0;
        if (T6MoveWeapons.HasPerk(ps, 0x2a, hooks) && (pm.SessionModeState & 0x10) != 0)
        {
            if (((buttons >> 0x1d) & 1) == 0 && (int)buttons >= 0)
                return ((buttons >> 7) & 1) != 0;
            return true;
        }
        if (((buttons >> 0x15) & 1) != 0 || ((buttons >> 0x1b) & 1) != 0 || ((buttons >> 0x1d) & 1) != 0 ||
            (int)buttons < 0 || ((buttons >> 0x1a) & 1) != 0 || ((buttons >> 0x11) & 1) != 0 ||
            ((buttons >> 0x10) & 1) != 0)
            return true;
        if (((buttons >> 0x17) & 1) != 0 && !T6MoveWeapons.WeaponBlocksProne(ps.WeaponData, hooks))
            return true;
        int weaponstate = ps.Weaponstate;
        if (((buttons >> 0x16) & 1) == 0 && ps.Leanf == 0.0f &&
            (((buttons >> 7) & 1) == 0 || T6MoveWeapons.OffhandSlotIsEquipment(ps.WeaponData, hooks)) &&
            weaponstate != 0x13 && weaponstate != 0x14 && weaponstate != 0x15 &&
            (weaponstate < 0x16 || 0x1d < weaponstate) && weaponstate != 0x2a && weaponstate != 0x2b &&
            (weaponstate < 0x1e || 0x22 < weaponstate) && (ps.PmFlags & 0x400000) == 0)
            return ((ps.PmFlags >> 0x12) & 1) != 0;
        return true;
    }

    // PM_SprintStartInterferingButtons (server 0x00847210; bg_pmove.obj source.cpp:611).
    internal static bool StartInterferingButtons(T6PlayerState ps, int forwardSpeed, uint buttons, T6Pmove pm,
        IT6PmoveHooks hooks)
    {
        if ((ps.PmFlags & T6PmFlags.Ladder) != 0 || ps.Waterlevel >= 2 ||
            forwardSpeed <= pm.Dvars.PlayerSprintForwardMinimum)
            return true;
        if (T6MoveWeapons.HasPerk(ps, 0x2a, hooks) && (pm.SessionModeState & 0x10) != 0)
        {
            if (((buttons >> 0x1d) & 1) == 0 && (int)buttons >= 0)
                return ((buttons >> 7) & 1) != 0;
            return true;
        }
        if (((buttons >> 0x15) & 1) != 0 || ((buttons >> 0x1b) & 1) != 0 || ((buttons >> 0x1d) & 1) != 0 ||
            (int)buttons < 0 || ((buttons >> 0x1a) & 1) != 0 || ((buttons >> 0x11) & 1) != 0 ||
            ((buttons >> 0x10) & 1) != 0)
            return true;
        if (((buttons >> 7) & 1) != 0 && !T6MoveWeapons.OffhandSlotIsEquipment(ps.WeaponData, hooks))
            return true;
        if (ps.Leanf != 0.0f)
            return true;
        uint pmFlags = ps.PmFlags;
        if ((pmFlags & 0x1001c) != 0)
            return true;
        if ((pmFlags & T6PmFlags.Jumped) != 0 && ps.PmTime == 0)
            return false;
        int weaponstate = ps.Weaponstate;
        if (weaponstate == 0x13 || weaponstate == 0x14 || weaponstate == 0x15 ||
            (0x16 <= weaponstate && weaponstate <= 0x1d) || (0x1e <= weaponstate && weaponstate <= 0x22))
            return true;
        if (T6MoveWeapons.OffhandSlotIsEquipment(ps.WeaponData, hooks) &&
            (weaponstate == 6 || weaponstate == 7 || weaponstate == 8 || weaponstate == 0x28))
            return true;
        if ((pmFlags & 0x400000) != 0)
            return true;
        return ((pmFlags >> 0x15) & 1) != 0;
    }
}
