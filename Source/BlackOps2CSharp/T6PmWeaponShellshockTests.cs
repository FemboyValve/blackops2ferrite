using System.Numerics;

namespace T6.Game;

// PM_Weapon_StartFiring's shellshock gate (server 008691a7..008691e3): ANIM_ET_FIREWEAPON is skipped while pm_flags
// 0x10000 is set and bg_shellshockParms[ps->shellshockIndex].animation.affect (+0x1d8) is nonzero.
internal static class T6PmWeaponShellshockTests
{
    sealed class RecordingHost(IT6MoveEnvironment env, IT6WeaponDefs defs, T6WeaponDvars dvars) : T6PmWeaponHost(env, defs, dvars)
    {
        internal readonly List<int> Events = [];
        public override void AnimScriptEvent(T6Pmove pm, T6Pml pml, int animEvent, int isContinue, int force) => Events.Add(animEvent);
    }

    [HudSuite("pm-weapon-shellshock")]
    static void StartFiringUnderShellshock(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        uint weapon = g.G_GetWeaponForFullName("fiveseven_mp");
        rig.Check(weapon != 0 && g.WeaponDefs.Def(weapon).weapType is not (T6WeapType.WEAPTYPE_GRENADE or T6WeapType.WEAPTYPE_MINE),
            "a registered bullet weapon to fire");
        if (weapon == 0) return;
        var bank = g.ShellShockParameters;
        byte saved = bank[5][0x1d8];
        try
        {
            var pmoveHost = new T6PmoveHost(new ServerPmoveWorld(g), new T6MovementDvars());
            var host = new RecordingHost(pmoveHost, g.WeaponDefs, g.LiveWeaponDvars.Values);
            var machine = new T6PmWeapon(g.WeaponDefs, g.LiveWeaponDvars.Values, host);
            List<int> Fire(uint pmFlags, int shockIndex)
            {
                host.Events.Clear();
                var pm = new T6Pmove();
                pm.Ps.WeaponData = weapon;
                pm.Ps.PmFlags = pmFlags;
                pm.Ps.ShellshockIndex = shockIndex;
                machine.StartFiring(pm, new T6Pml(), 0);
                return host.Events;
            }

            uint address = 0;
            try { Fire(0x10000, 5); }
            catch (T6WeaponTrap trap) { address = trap.Address; }
            rig.Check(address == 0x008691b0, "a weapon host without bg_shellshockParms is a loud trap under shellshock");
            rig.Check(Fire(0, 5).SequenceEqual([T6AnimEvent.FireWeapon]), "without shellshock the table is not read and the fire is announced");

            pmoveHost.BindShellShockParameters(bank);
            host.ShellshockAnimation = pmoveHost.ShellshockAnimationAffect;
            bank[5][0x1d8] = 0;
            rig.Check(Fire(0x10000, 5).SequenceEqual([T6AnimEvent.FireWeapon]),
                "a shellshock whose parameters do not affect the animation announces ANIM_ET_FIREWEAPON");
            bank[5][0x1d8] = 1;
            rig.Check(Fire(0x10000, 5).Count == 0, "a shellshock with animation.affect set skips ANIM_ET_FIREWEAPON");
            rig.Check(Fire(0, 5).SequenceEqual([T6AnimEvent.FireWeapon]), "the table is ignored once pm_flags 0x10000 is clear");

            // The production wiring: T6PmoveHost.AttachWeapons hands the weapon host the pmove host's table.
            pmoveHost.AttachWeapons(g.WeaponDefs, g.LiveWeaponDvars.Values);
            var attached = new T6Pmove();
            attached.Ps.WeaponData = weapon; attached.Ps.PmFlags = 0x10000; attached.Ps.ShellshockIndex = 5;
            address = 0;
            try { pmoveHost.Weapons!.StartFiring(attached, new T6Pml(), 0); }
            catch (T6WeaponTrap trap) { address = trap.Address; }
            rig.Check(address == 0, "the attached weapon machine answers the shellshock gate from the bound table");
        }
        finally { bank[5][0x1d8] = saved; }
    }
}
