using T6.Content.Gsc;

namespace T6.Game;

internal sealed partial class T6ServerGame
{
    // G_ClientDoPerFrameNotifies, recovered source_part57.cpp:2260.
    // Runs for every in-use player before Scr_IncTime, preserving transition order.
    void G_ClientDoPerFrameNotifies(uint ent)
    {
        uint client = mem.U32(ent + GE.client);
        int number = mem.I32(ent + GE.s_number);
        uint weapon = mem.U32(client + GL.playerState_s.weapon);
        uint lastWeaponAddress = client + (uint)GC.AfterSess(GL.gclient_t.lastWeapon);
        if (mem.U32(lastWeaponAddress) != weapon)
        {
            AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, mem.U32(lastWeaponAddress)));
            AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
            GscVm.Scr_NotifyNum(inst, number, 0, scr_const["weapon_change"], 2);
            mem.U32(lastWeaponAddress) = weapon;
        }
        int state = mem.I32(client + GL.playerState_s.weaponstate);
        uint raising = client + (uint)GC.AfterSess(GL.gclient_t.previouslyBeganWeaponRaise);
        if (state == 1 || state == 2)
        {
            if (mem.U8(raising) == 0)
            {
                AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
                GscVm.Scr_NotifyNum(inst, number, 0, scr_const["weapon_raising"], 1);
            }
            mem.U8(raising) = 1;
        }
        else if (mem.U8(raising) != 0)
        {
            AddString(T6BgWeaponsAttach.GetWeaponName(WeaponDefs, weapon));
            GscVm.Scr_NotifyNum(inst, number, 0, scr_const["weapon_change_complete"], 1);
            mem.U8(raising) = 0;
        }
        void Transition(int field, bool active, string begin, string end)
        {
            uint address = client + (uint)GC.AfterSess(field);
            if (active != (mem.U8(address) != 0))
                GscVm.Scr_NotifyNum(inst, number, 0, scr_const[active ? begin : end], 0);
            mem.U8(address) = (byte)(active ? 1 : 0);
        }
        bool alive = mem.I32(client + GL.playerState_s.pm_type) < 10;
        Transition(GL.gclient_t.previouslyFiring, alive && (state == 6 || state == 0x28), "begin_firing", "end_firing");
        Transition(GL.gclient_t.previouslyUsingNightVision, (mem.U32(client + GL.playerState_s.weapFlags) & 0x40) != 0,
            "night_vision_on", "night_vision_off");
        Transition(GL.gclient_t.previouslyDTP, alive && state is >= 0x31 and <= 0x33, "dtp_start", "dtp_end");
        int sprint = mem.I32(client + GL.playerState_s.sprintState + GL.SprintState.lastSprintStart);
        Transition(GL.gclient_t.previouslySprinting, sprint != 0
            && mem.I32(client + GL.playerState_s.sprintState + GL.SprintState.lastSprintEnd) < sprint,
            "sprint_begin", "sprint_end");
    }
}
