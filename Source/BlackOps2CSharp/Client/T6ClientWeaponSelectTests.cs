namespace T6.Game;

// The cgame's weapon selection owner (T6ClientWeaponSelect.cs): CG_SelectWeaponIndex 0053a7d0, CG_CycleWeapon 0069bae0,
// CG_ActionSlotDown 0042e6b0 and the alt-weapon toggle 007e3070, over the real weapon definitions of the map's zones.
internal static class T6ClientWeaponSelectTests
{
    sealed class Cgame : IT6WeaponSelectCgame
    {
        public int Time { get; set; } = 10000;
        public bool DemoPlaying { get; set; }
        public uint? NextSnapOtherFlags { get; set; } = 4;
        public bool InKillCam { get; set; }
        public bool AlwaysSwitchAwayFromBriefcase => true;
        public bool UseWeaponSwitchReloadCancel { get; set; } = true;
        public bool AltModeKillstreakFix => true;
        public bool IsZombies { get; set; }
        public bool ZombieAllowSwitchToDetonatorOnly { get; set; }
        public int BriefcaseAnimType => -1;
        public List<int> Hints = [];
        public void SetInvalidCmdHint(int type) => Hints.Add(type);
        public int WeaponSelectTime { get; set; }
        public int AmmoFade;
        public void StampAmmoFadeTime() => AmmoFade = Time;
        public int Notifies;
        public void MenuShowNotify(int type) { if (type == 1) ++Notifies; }
        public List<(uint Weapon, bool Snapshot)> Selected = [];
        public void WeaponSelected(uint weapon, bool snapshotPlayerState) => Selected.Add((weapon, snapshotPlayerState));
        public int ToggleAdsClears;
        public void ClearToggleAds() => ++ToggleAdsClears;
    }

    [HudSuite("weapon-select")]
    static void WeaponSelect(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        IT6WeaponDefs defs = g.WeaponDefs;
        // BG_ClearWeaponDef registers "none" as weapon 0; the rig's registry starts without it.
        uint savedNone = g.WeaponRegistry.bg_weaponVariantDefs[0];
        if (savedNone == 0)
            g.WeaponRegistry.bg_weaponVariantDefs[0] = g.Database.Find(T6.Content.Loader.XAssetType.Weapon, "none")?.Header ?? 0;
        try { Run(rig, g, defs); }
        finally { g.WeaponRegistry.bg_weaponVariantDefs[0] = savedNone; }
    }

    static void Run(T6HudRig rig, T6ServerGame g, IT6WeaponDefs defs)
    {
        uint rifle = g.G_GetWeaponForFullName("an94_mp"), pistol = g.G_GetWeaponForFullName("fiveseven_mp");
        uint tarGl = g.G_GetWeaponForFullName("tar21_mp+gl"), launcher = T6BgWeapons.GetAltWeapon(defs, tarGl);
        rig.Check(rifle != 0 && pistol != 0 && tarGl != 0 && (launcher & 0xff) != 0 &&
            defs.Def(launcher).inventoryType == T6InventoryType.WEAPINVENTORY_ALTMODE &&
            defs.Def(rifle).inventoryType == T6InventoryType.WEAPINVENTORY_PRIMARY &&
            defs.Def(pistol).inventoryType == T6InventoryType.WEAPINVENTORY_PRIMARY,
            "fixtures: two primaries and a TAR-21 with its alt-mode launcher");

        T6PlayerState Player(params uint[] held)
        {
            var ps = new T6PlayerState { WeaponData = held[0] };
            for (int i = 0; i < held.Length; ++i)
            {
                ps.HeldWeapons[i].Weapon = held[i];
                ps.AmmoInClip[i] = 5;
                ps.AmmoNotInClip[i] = 10;
            }
            return ps;
        }

        // ---- CG_CycleWeapon ----
        {
            var cg = new Cgame();
            var state = new T6WeaponSelectState { Cgame = cg };
            var ps = Player(rifle, pistol);
            state.SeedInitialSnapshot(ps);
            rig.Check(state.WeaponSelect == rifle, "the first snapshot seeds cg.weaponSelect");
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == pistol && state.WeaponLatestPrimary == pistol, "weapnext selects the next primary and remembers it as the latest primary");
            rig.Check(cg.WeaponSelectTime == 10000 && cg.Notifies == 1 && cg.Selected.SequenceEqual([(pistol, false)]) && cg.ToggleAdsClears == 1,
                "the cycle stamps cg.weaponSelectTime, shows the weapon info and the selection publishes the HUD select and leaves toggled ADS");
            state.Apply(new T6WeaponControls(0, false, false, -1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle, "weapprev walks the held slots backwards");
            var cmd = new T6UserCmd();
            state.Finish(cmd, 1, ps, defs);
            rig.Check(cmd.WeaponData == rifle && cmd.LastWeaponAltModeSwitch == 0 && cmd.ButtonBits0 == 0 && cmd.ButtonBits1 == 0 && cmd.LastInput == 1,
                "CL_CreateCmd carries the selected weapon; no alt weapon is remembered for a plain primary");

            // The gate 007e2f40.
            cg.NextSnapOtherFlags = 0;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle, "a next snapshot without otherFlags 4 allows no cycle");
            cg.NextSnapOtherFlags = null;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle, "no next snapshot: no cycle");
            cg.NextSnapOtherFlags = 4;
            ps.PmFlags = 4;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle, "pm_flags 4 allows no cycle");
            ps.PmFlags = 0;
            cg.WeaponSelectTime = cg.Time + 1;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle, "a select time in the future allows no cycle");
            cg.WeaponSelectTime = 0;

            // One held weapon: the walk finds nothing and the held selection stays.
            var single = Player(rifle);
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), single, defs);
            rig.Check(state.WeaponSelect == rifle, "one held primary: weapnext keeps it");

            // A reload forces the select unless cg_useWeaponSwitchReloadCancel.
            cg.UseWeaponSwitchReloadCancel = false;
            ps.Weaponstate = 0xb;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == pistol && state.WeaponForcedSelect, "a select during a reload is forced without cg_useWeaponSwitchReloadCancel");
            ps.Weaponstate = 0;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == pistol, "cg.weaponForcedSelect allows no further cycle");
        }

        // ---- no cgame: cg.nextSnap is NULL ----
        {
            var state = new T6WeaponSelectState();
            var ps = Player(rifle, pistol);
            state.SeedInitialSnapshot(ps);
            ps.ActionSlotType[0] = 3;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, 0, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle && state.ExtraButtons0 == 0 && state.ExtraButtons1 == 0, "without a cgame a cycle and an action slot do nothing");
            state.ServerSelectWeapon(pistol, ps, defs);
            rig.Check(state.WeaponSelect == pistol, "the server's 'h' selects a held weapon");
        }

        // ---- CG_ActionSlotDown ----
        {
            var cg = new Cgame();
            var state = new T6WeaponSelectState { Cgame = cg };
            var ps = Player(tarGl, pistol, launcher);
            ps.ActionSlotType[0] = 1;
            ps.ActionSlotType[2] = 2;
            ps.ActionSlotType[3] = 3;
            state.SeedInitialSnapshot(ps);
            T6UserCmd Command()
            {
                var cmd = new T6UserCmd();
                state.Finish(cmd, 1, ps, defs);
                return cmd;
            }

            // Type 1 (a specified weapon): in MP only the slot's button goes out; Engine.ActionSlotSelectWeapon selects it.
            ps.ActionSlotParam[0] = pistol;
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 0, 1), ps, defs);
            var c = Command();
            rig.Check(c.ButtonBits1 == 0x40000 && c.ButtonBits0 == 0 && state.WeaponSelect == tarGl && state.LastActionSlotTime == 0 && cg.AmmoFade == 10000,
                "action slot 1 of type weapon (MP): button 0x40000 of word 1, the ammo counter fade, nothing handled in CG_ActionSlotDown");
            rig.Check(state.ActionSlotSelectWeapon(0, ps, defs) && state.WeaponSelect == pistol && state.LastActionSlotTime == 0,
                "Engine.ActionSlotSelectWeapon selects ps.ActionSlotParam[0] without stamping LastActionSlotTime");
            state.SelectWeapon(tarGl, ps, defs);
            // In Zombies (sSessionModeState & 0x10 != 0), CG_ActionSlotDown selects ps.ActionSlotParam[slot] directly.
            cg.IsZombies = true;
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 0, 1), ps, defs);
            c = Command();
            rig.Check(c.ButtonBits1 == 0x40000 && state.WeaponSelect == pistol && state.LastActionSlotTime == 10000,
                "action slot 1 of type weapon (Zombies): selects ps.ActionSlotParam[0] directly and stamps LastActionSlotTime");
            cg.IsZombies = false;
            cg.Time = 10500;
            state.SelectWeapon(tarGl, ps, defs);
            cg.Time = 10000;
            cg.ToggleAdsClears = 0;
            state.Clear();
            state.SeedInitialSnapshot(ps);
            rig.Check(state.ExtraButtons1 == 0, "CL_CreateCmd clears the extra button words");
            foreach (var (slot, bit) in new[] { (1, 0x20000u), (2, 0x10000u), (3, 0x8000u) })
            {
                ps.WeapFlags = 0x80;        // the buttons are raised before the weapFlags 0x80 return
                state.Apply(new T6WeaponControls(0, false, false, 0, false, slot, 1), ps, defs);
                ps.WeapFlags = 0;
                c = Command();
                rig.Check(c.ButtonBits1 == bit && c.ButtonBits0 == 0, $"action slot {slot + 1}: button 0x{bit:x} of word 1");
            }

            // Type 3 (nightvision): button 0x2000 of word 0 and the 250 ms gate.
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 3, 1), ps, defs);
            c = Command();
            rig.Check(c.ButtonBits0 == 0x2000 && c.ButtonBits1 == 0x8000 && state.LastActionSlotTime == 10000, "action slot of type nightvision: button 0x2000 of word 0, handled");
            cg.Time = 10249;
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 3, 1), ps, defs);
            c = Command();
            rig.Check(c.ButtonBits0 == 0 && c.ButtonBits1 == 0, "within 250 ms of a handled action slot nothing happens, not even the button");
            cg.Time = 10250;

            // Type 2: the alt-weapon toggle.
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 2, 1), ps, defs);
            c = Command();
            rig.Check(state.WeaponSelect == launcher && c.WeaponData == launcher && c.ButtonBits1 == 0x10000 && state.LastActionSlotTime == 10250,
                "action slot of type altweapon selects the alt-mode weapon");
            rig.Check(c.LastWeaponAltModeSwitch == tarGl && state.GetLastWeaponForAlt(ps, defs, tarGl) == launcher,
                "cg.lastWeaponForAlt remembers the pair: the command's lastWeaponAltModeSwitch is the weapon the alt mode came from");
            rig.Check(state.WeaponLatestPrimary == tarGl, "the latest primary of an alt-mode weapon is the weapon it came from");
            rig.Check(cg.ToggleAdsClears == 0, "an alt switch keeps toggled ADS");
            ps.WeaponData = launcher;
            cg.Time = 10600;
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 2, 1), ps, defs);
            c = Command();
            rig.Check(state.WeaponSelect == tarGl && c.LastWeaponAltModeSwitch == 0 && state.GetLastWeaponForAlt(ps, defs, launcher) == 0,
                "the toggle goes back to the weapon the alt mode came from and forgets the pair");
            ps.WeaponData = tarGl;

            // Weapon states that allow no toggle (007e1160): the button still goes out.
            cg.Time = 11000;
            ps.Weaponstate = 2;
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 2, 1), ps, defs);
            c = Command();
            rig.Check(state.WeaponSelect == tarGl && c.ButtonBits1 == 0x10000 && state.LastActionSlotTime == 10600, "no alt toggle while the weapon is raising");
            ps.Weaponstate = 0;

            // No ammo for the alt-mode weapon.
            int launcherSlot = 2;
            ps.AmmoInClip[launcherSlot] = 0;
            ps.AmmoNotInClip[launcherSlot] = 0;
            bool ownClip = T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, launcher) != T6BgWeaponsAmmo.GetWeaponForAmmoClip(defs, tarGl) &&
                T6BgWeaponsAmmo.GetAmmoInClip(defs, ps, launcher) == 0 && T6BgWeaponsAmmo.GetAmmoNotInClip(defs, ps, launcher) == 0 &&
                !defs.Def(launcher).unlimitedAmmo;
            rig.Check(ownClip, "the launcher fixture has its own clip, now empty");
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 2, 1), ps, defs);
            c = Command();
            rig.Check(state.WeaponSelect == tarGl && cg.Hints.SequenceEqual([1]) && state.LastActionSlotTime == 10600,
                "an empty alt-mode weapon is not selected: the no-ammo hint (type 1)");

            // A cycle from the alt mode goes back to its primary; a cycle skips alt-mode weapons.
            ps.AmmoInClip[launcherSlot] = 1;
            state.Apply(new T6WeaponControls(0, false, false, 0, false, 2, 1), ps, defs);
            rig.Check(state.WeaponSelect == launcher, "the toggle selects the launcher again");
            ps.WeaponData = launcher;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == tarGl, "weapnext in the alt mode selects the weapon it came from");
            ps.WeaponData = tarGl;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == pistol, "weapnext goes on to the next primary");
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == tarGl, "weapnext skips the alt-mode weapon's slot");

            state.Clear();
            rig.Check(state.WeaponLatestPrimary == 0 && state.LastActionSlotTime == 0 && state.GetLastWeaponForAlt(ps, defs, launcher) == 0,
                "a new session clears the selection owner");
        }

        // ---- CG_SelectInventoryWeapon ----
        {
            var cg = new Cgame();
            var state = new T6WeaponSelectState { Cgame = cg };
            var ps = Player(rifle, pistol);
            state.SeedInitialSnapshot(ps);
            var inventoryKey = new T6WeaponControls(0, false, false, 0, true, null, 1);
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == rifle && state.LastActionSlotTime == 0, "no inventory weapon: the inventory key does nothing");
            ps.InventoryWeapon = pistol;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == pistol && state.LastActionSlotTime == 10000, "the inventory key selects ps.inventoryWeapon and starts the action slot interval");
            cg.Time = 10100;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == pistol, "within 250 ms the key does nothing");
            cg.Time = 10300;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == rifle && state.LastActionSlotTime == 10300,
                "the key on the selected inventory weapon (which is the latest primary) cycles on");
            // An inventory weapon without ammo is still selected; any other empty weapon is not (00622fe3..0062301f).
            cg.Time = 11000;
            ps.AmmoInClip[1] = ps.AmmoNotInClip[1] = 0;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == pistol, "the inventory weapon is selected without ammo");
            // An offhand in use (weapon states 0x16..0x1d) allows no request.
            cg.Time = 12000;
            ps.WeaponData = pistol;
            ps.InventoryWeapon = rifle;
            ps.Weaponstate = 0x16;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == pistol, "no inventory request while an offhand is in use");
            ps.Weaponstate = 0;
            ps.WeapFlags = 0x80;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == pistol, "no inventory request with weapFlags 0x80");
            ps.WeapFlags = 0;
            state.Apply(inventoryKey, ps, defs);
            rig.Check(state.WeaponSelect == rifle, "the request goes through afterwards");
        }

        // ---- CG_OutOfAmmoChange ----
        {
            var cg = new Cgame();
            var state = new T6WeaponSelectState { Cgame = cg };
            var ps = Player(rifle, pistol);
            state.SeedInitialSnapshot(ps);
            ps.AmmoInClip[0] = ps.AmmoNotInClip[0] = 0;
            state.OutOfAmmoChange(ps, defs);
            rig.Check(state.WeaponSelect == pistol && state.WeaponForcedSelect, "an empty weapon switches to the next primary with ammo, as a forced select");
            ps.WeaponData = pistol;
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == pistol, "the forced select allows no cycle");
            state.ClearForcedSelect();      // EV_RAISE_WEAPON
            state.Apply(new T6WeaponControls(0, false, false, 1, false, null, 1), ps, defs);
            rig.Check(state.WeaponSelect == rifle && !state.WeaponForcedSelect, "the raise event ends the forced select");

            // Nothing else has ammo: the weapon stays and the forced select ends.
            ps.WeaponData = rifle;
            ps.AmmoInClip[1] = ps.AmmoNotInClip[1] = 0;
            state.OutOfAmmoChange(ps, defs);
            rig.Check(state.WeaponSelect == rifle && !state.WeaponForcedSelect, "no weapon with ammo: the empty weapon stays selected");

            // No weapon in hand: the latest primary comes back.
            ps.AmmoInClip[1] = 5;
            state.OutOfAmmoChange(ps, defs);
            rig.Check(state.WeaponSelect == pistol && state.WeaponLatestPrimary == pistol, "fixture: the pistol is the latest primary");
            state.ClearForcedSelect();
            ps.WeaponData = 0;
            state.ServerSelectWeapon(rifle, ps, defs);
            state.OutOfAmmoChange(ps, defs);
            rig.Check(state.WeaponSelect == rifle && state.WeaponLatestPrimary == rifle, "fixture: the rifle is selected with no weapon in hand");

            // An empty alt mode goes back to the weapon it came from.
            var alt = Player(tarGl, pistol, launcher);
            var altState = new T6WeaponSelectState { Cgame = cg };
            altState.SeedInitialSnapshot(alt);
            alt.ActionSlotType[2] = 2;
            altState.Apply(new T6WeaponControls(0, false, false, 0, false, 2, 1), alt, defs);
            rig.Check(altState.WeaponSelect == launcher, "fixture: the launcher is selected");
            alt.WeaponData = launcher;
            alt.AmmoInClip[2] = alt.AmmoNotInClip[2] = 0;
            altState.OutOfAmmoChange(alt, defs);
            rig.Check(altState.WeaponSelect == tarGl && !altState.WeaponForcedSelect, "an empty alt mode goes back to its weapon; no forced select");

            // The dual-wield test of EV_NOAMMO.
            rig.Check(!T6WeaponSelectState.OutOfAmmoKeepsWeapon(ps, defs, rifle), "a single weapon's empty event always asks for the change");

            // No cgame: nothing.
            var bare = new T6WeaponSelectState();
            var barePs = Player(rifle, pistol);
            bare.SeedInitialSnapshot(barePs);
            barePs.AmmoInClip[0] = barePs.AmmoNotInClip[0] = 0;
            bare.OutOfAmmoChange(barePs, defs);
            rig.Check(bare.WeaponSelect == rifle && !bare.WeaponForcedSelect, "without a next snapshot CG_OutOfAmmoChange does nothing");

            // CG_EntityEvent's hooks (T6ClientEntityEvents): EV_NOAMMO on the viewed player runs the change, a raise
            // event ends the forced select.
            var hooked = new T6WeaponSelectState { Cgame = cg };
            var viewed = Player(rifle, pistol);
            viewed.OtherFlags = 4;
            hooked.SeedInitialSnapshot(viewed);
            var events = new T6ClientWeaponEvents(defs, 0).Events;
            events.Report = _ => { };
            events.WeaponSelect = hooked;
            events.PredictedPlayerState = () => viewed;
            events.Prediction(viewed);
            viewed.AmmoInClip[0] = viewed.AmmoNotInClip[0] = 0;
            viewed.PredictableEvents[0] = 0x0d; viewed.PredictableEventSequence = 1;
            events.Prediction(viewed);
            rig.Check(hooked.WeaponSelect == pistol && hooked.WeaponForcedSelect, "EV_NOAMMO on the viewed player switches away from the empty weapon");
            viewed.PredictableEvents[1] = 0x18; viewed.PredictableEventSequence = 2;
            events.Prediction(viewed);
            rig.Check(!hooked.WeaponForcedSelect, "EV_RAISE_WEAPON ends the forced select");

            // The offhand events: EV_SWITCH_OFFHAND sets cg.equippedOffHand, EV_EMPTY_OFFHAND moves it to the first
            // available offhand of the same slot; both only for the viewed predicted client.
            uint frag = g.G_GetWeaponForFullName("frag_grenade_mp"), flash = g.G_GetWeaponForFullName("flash_grenade_mp");
            rig.Check(frag != 0 && flash != 0, "fixtures: a lethal and a tactical grenade");
            viewed.PredictableEvents[2] = 0x31; viewed.PredictableEventParms[2] = unchecked((int)flash); viewed.PredictableEventSequence = 3;
            events.Prediction(viewed);
            rig.Check(hooked.EquippedOffHand == flash, "EV_SWITCH_OFFHAND sets the equipped offhand");
            viewed.HeldWeapons[2].Weapon = frag; viewed.AmmoInClip[2] = 1;
            hooked.SetEquippedOffHand(frag);
            viewed.PredictableEvents[3] = 0x10; viewed.PredictableEventSequence = 4;
            events.Prediction(viewed);
            rig.Check(hooked.EquippedOffHand == frag, "EV_EMPTY_OFFHAND keeps the offhand while it is the slot's first available one");
            var other = new T6PlayerState { ClientNum = 0, OtherFlags = 0, WeaponData = rifle };
            var foreign = new T6ClientWeaponEvents(defs, 0).Events;
            foreign.Report = _ => { };
            var untouched = new T6WeaponSelectState { Cgame = cg };
            foreign.WeaponSelect = untouched; foreign.PredictedPlayerState = () => other;
            foreign.Prediction(other);
            other.PredictableEvents[0] = 0x31; other.PredictableEventParms[0] = unchecked((int)flash); other.PredictableEventSequence = 1;
            foreign.Prediction(other);
            rig.Check(untouched.EquippedOffHand == 0, "an offhand event of a player the client does not view changes nothing");
        }

        // ---- the player state carries actionSlotType through the bridge ----
        {
            var mem = g.mem;
            uint client = T6GameMemory.Client(0);
            int[] saved = [.. Enumerable.Range(0, 4).Select(i => mem.I32(client + (uint)(GL.playerState_s.actionSlotType + i * 4)))];
            try
            {
                for (int i = 0; i < 4; ++i)
                    mem.I32(client + (uint)(GL.playerState_s.actionSlotType + i * 4)) = i + 1 & 3;
                var ps = new T6PlayerState();
                T6PlayerStateWeaponBridge.Load(mem, client, ps);
                rig.Check(ps.ActionSlotType.SequenceEqual([1, 2, 3, 0]) && ps.Clone().ActionSlotType.SequenceEqual([1, 2, 3, 0]) &&
                    !ReferenceEquals(ps.Clone().ActionSlotType, ps.ActionSlotType), "ps.actionSlotType loads from the playerState and clones");
            }
            finally
            {
                for (int i = 0; i < 4; ++i)
                    mem.I32(client + (uint)(GL.playerState_s.actionSlotType + i * 4)) = saved[i];
            }
        }
    }
}
