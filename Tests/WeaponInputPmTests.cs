using T6.Content.LuiCod;
using T6.Game;

// Weapon-input checks over the REAL weapon PM: bindings -> ClientKbuttons -> bridge -> T6UserCmdBuilder -> T6PmoveDriver.Pmove1
// with the production weapon state machine (T6PmWeapon, attached through T6PmoveHost.AttachWeapons and reached through the
// production T6PmoveHostWeapons hook mapping) running inside T6PmoveSingle.Run. Nothing sets the ADS flag, the fire eFlag or
// ps.weapon by hand: the PM derives them from the usercmd the client built.
//
// This file needs the whole game source (T6PmWeapon*, T6PmoveHost*, T6WeaponPmoveWorld), so it is compiled by the full
// plugin + game validation project (.task/validation/Game.csproj style), not by the explicit-subset MovementMathTests.
// Movement is the harness's (LaneHTests.SliceHooks: no ground, no traces); only the weapon hooks go to the production host.
//
// What is set up by hand is server state, never input: ps.OtherFlags 4 (the server's "ADS allowed", PM_IsAdsAllowed 00863490),
// the held weapons and their ammo.
static class WeaponInputPmTests
{
    const int ATTACK1 = 1, ATTACK0 = 2, SPEED_THROW1 = 13, SPEED_THROW0 = 14, WEAPNEXT = 106, TOGGLEADS = 117, LEAVEADS = 118;

    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception("WeaponInputPm: " + label);
        }

        // ---- ADS: +speed_throw / toggleads -> request bit -> the production PM raises the ADS flag and lerps ----
        {
            var rig = new PmRig();
            rig.Frame();
            Check("idle: no ADS", (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) == 0 && rig.Pm.Ps.FWeaponPosFrac == 0f);

            rig.Kb.ExecBinding(SPEED_THROW1, 1, 1f);
            T6UserCmd cmd = rig.Frame();
            Check("+speed_throw sends the request", (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) != 0);
            Check("the PM raises the ADS flag from the request", (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) != 0);
            rig.Frame();
            rig.Frame();
            Check("the ADS lerp reaches full ADS (100 ms transition)", rig.Pm.Ps.FWeaponPosFrac == 1f &&
                (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) != 0);

            rig.Kb.ExecBinding(SPEED_THROW0, 1, 0f);
            rig.Frame();
            Check("-speed_throw: the PM drops the ADS flag", (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) == 0);
            for (int i = 0; i < 6; ++i)
                rig.Frame();
            Check("and the lerp returns to the hip", rig.Pm.Ps.FWeaponPosFrac == 0f);

            // toggleads: no key held, the toggle flag alone keeps ADS.
            rig.Kb.ExecBinding(TOGGLEADS, 1, 1f);
            rig.Frame();
            Check("toggleads: ADS without a held key", (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) != 0);
            rig.Frame();
            Check("toggleads: stays", (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) != 0);
            rig.Kb.ExecBinding(LEAVEADS, 1, 1f);
            rig.Frame();
            Check("leaveads: out of ADS", (rig.Pm.Ps.PmFlags & T6PmFlags.Ads) == 0);

            // The server gates ADS (otherFlags 4); the request alone is not enough.
            var gated = new PmRig();
            gated.Pm.Ps.OtherFlags = 0;
            gated.Kb.ExecBinding(SPEED_THROW1, 1, 1f);
            gated.Frame();
            Check("ADS not allowed by the server: the request does not raise the flag", (gated.Pm.Ps.PmFlags & T6PmFlags.Ads) == 0);
        }

        // ---- +attack: the production PM fires the weapon from the client's usercmd ----
        {
            var rig = new PmRig();
            int clipBefore = rig.Pm.Ps.AmmoInClip.Sum();
            rig.Frame();
            Check("idle: no fire", (rig.Pm.Ps.EFlags & 0x40) == 0 && rig.Pm.Ps.AmmoInClip.Sum() == clipBefore);
            rig.Kb.ExecBinding(ATTACK1, 1, 1f);
            T6UserCmd cmd = rig.Frame();
            Check("+attack is the retail sign-bit word", cmd.ButtonBits0 == 0x80000000u);
            Check("the PM raises the fire eFlag", (rig.Pm.Ps.EFlags & 0x40) != 0);
            Check("the weapon state machine fired (ammo used)", rig.Pm.Ps.AmmoInClip.Sum() == clipBefore - 1);
            rig.Kb.ExecBinding(ATTACK0, 1, 0f);
            for (int i = 0; i < 12; ++i)
                rig.Frame();
            Check("released: no fire flag", (rig.Pm.Ps.EFlags & 0x40) == 0);
        }

        // ---- weapon selection: weapnext -> select -> usercmd weapon -> the production PM switches ps.weapon ----
        {
            var rig = new PmRig();
            rig.Frame();
            Check("starts on weapon 1", rig.Pm.Ps.WeaponData == 1u);
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            T6UserCmd cmd = rig.Frame();
            Check("weapnext asks for weapon 2", cmd.WeaponData == 2u);
            Check("the PM completes the weapon change to 2", rig.Settle(() => rig.Pm.Ps.WeaponData == 2u && rig.Pm.Ps.Weaponstate == 0));
            for (int i = 0; i < 10; ++i)
                rig.Frame();
            Check("and stays on 2", rig.Pm.Ps.WeaponData == 2u && rig.Pm.Ps.Weaponstate == 0);
        }

        // ---- the server-forced switch to a weapon the player still holds (G_SelectWeapon: command 'h', CG 007d09a1) ----
        {
            // Control: the server moved ps.weapon to 2 but the client never heard of it. The PM compares ps.weapon with
            // the client's cmd.weapon (1) and switches BACK: this is the contract the 'h' command exists to satisfy.
            var stale = new PmRig();
            stale.Pm.Ps.WeaponData = 2u;
            Check("without the server command the PM switches back to the client's select",
                stale.Settle(() => stale.Pm.Ps.WeaponData == 1u && stale.Pm.Ps.Weaponstate == 0));

            // With the command (delivered against the snapshot playerState that holds both weapons) the next usercmd asks
            // for weapon 2, and the PM leaves ps.weapon alone.
            var rig = new PmRig();
            rig.Pm.Ps.WeaponData = 2u;
            T6PlayerState snapshot = rig.Pm.Ps.Clone();
            rig.Builder.Weapons.ServerSelectWeapon(2u, snapshot, rig.Defs);
            T6UserCmd cmd = rig.Frame();
            Check("the 'h' command retargets the select", cmd.WeaponData == 2u);
            for (int i = 0; i < 20; ++i)
                rig.Frame();
            Check("and the PM does not switch back", rig.Pm.Ps.WeaponData == 2u && rig.Pm.Ps.Weaponstate == 0);

            // A command for a weapon the snapshot does not hold is ignored (the select, hence the PM, is untouched).
            var ignored = new PmRig();
            ignored.Builder.Weapons.ServerSelectWeapon(5u, ignored.Pm.Ps.Clone(), ignored.Defs);
            Check("an unheld weapon command changes nothing", ignored.Frame().WeaponData == 1u);
        }

        Console.WriteLine($"Weapon input over the weapon PM: PASS ({checks} checks; bindings -> builder -> T6PmWeapon inside T6PmoveSingle).");
    }

    /// <summary>The world of a pmove host whose traces are never asked (movement is the harness's; the weapon questions are answered by the definitions).</summary>
    sealed class NullWorld : IT6PmoveWorld
    {
        public T6Trace HandlerTrace(System.Numerics.Vector3 start, System.Numerics.Vector3 mins, System.Numerics.Vector3 maxs, System.Numerics.Vector3 end, int passEntityNum, uint contentMask) =>
            throw new InvalidOperationException("the weapon-input PM test does not trace");
        public T6Trace TracePointWorld(System.Numerics.Vector3 start, System.Numerics.Vector3 end, uint contentMask) =>
            throw new InvalidOperationException("the weapon-input PM test does not trace");
        public T6Trace TracePointToEntity(System.Numerics.Vector3 start, System.Numerics.Vector3 end, int entityNum) =>
            throw new InvalidOperationException("the weapon-input PM test does not trace");
        public bool IsEntWalkable(T6Pmove pm, int entityNum) => true;
        public bool GetWaterForce(System.Numerics.Vector3 point, out System.Numerics.Vector3 direction, out float force)
        {
            direction = default;
            force = 0f;
            return false;
        }
        public IT6MantleAnims? MantleAnims => null;
        public T6MoveWeaponDef WeaponDef(uint weaponData) => throw new InvalidOperationException("answered by T6WeaponPmoveWorld");
        public T6MoveWeaponAttachment WeaponAttachment(uint weaponData, uint index) => throw new InvalidOperationException("answered by T6WeaponPmoveWorld");
        public T6MoveWeaponAttachment DefaultWeaponAttachment() => throw new InvalidOperationException("answered by T6WeaponPmoveWorld");
        public int AmmoInClip(T6PlayerState ps, uint weaponData) => throw new InvalidOperationException("answered by T6WeaponPmoveWorld");
    }

    /// <summary>The slice harness' movement hooks with the weapon hooks forwarded to the production weapon-attached pmove host.</summary>
    sealed class Hooks(T6PmoveHost weaponHost) : LaneHTests.SliceHooks, IT6PmoveHooks
    {
        readonly IT6PmoveHooks w = weaponHost;

        void IT6PmoveHooks.Weapon(T6Pmove pm, T6Pml pml) => w.Weapon(pm, pml);
        void IT6PmoveHooks.WeaponIdle(T6PlayerState ps) => w.WeaponIdle(ps);
        void IT6PmoveHooks.WeaponTurret(T6Pmove pm, T6Pml pml) => w.WeaponTurret(pm, pml);
        void IT6PmoveHooks.UpdateAimDownSightFlag(T6Pmove pm, T6Pml pml) => w.UpdateAimDownSightFlag(pm, pml);
        void IT6PmoveHooks.UpdateAimDownSightLerp(T6Pmove pm, T6Pml pml) => w.UpdateAimDownSightLerp(pm, pml);
        void IT6PmoveHooks.UpdateSpinLerp(T6Pmove pm, T6Pml pml) => w.UpdateSpinLerp(pm, pml);
        void IT6PmoveHooks.AdjustAimSpreadScale(T6Pmove pm, T6Pml pml) => w.AdjustAimSpreadScale(pm, pml);
        void IT6PmoveHooks.WeaponThrustCheck(T6Pmove pm, T6Pml pml) => w.WeaponThrustCheck(pm, pml);
        bool IT6PmoveHooks.OverlayReticleBlocksMove(T6PlayerState ps) => w.OverlayReticleBlocksMove(ps);
        bool IT6PmoveHooks.WeaponAmmoAvailable(T6PlayerState ps) => w.WeaponAmmoAvailable(ps);
        bool IT6PmoveHooks.IsDualWield(T6PlayerState ps) => w.IsDualWield(ps);
        uint IT6PmoveHooks.DualWieldWeaponData(T6PlayerState ps) => w.DualWieldWeaponData(ps);
        bool IT6PmoveHooks.WeaponUnlimitedAmmo(T6PlayerState ps, uint weaponData) => w.WeaponUnlimitedAmmo(ps, weaponData);
        bool IT6PmoveHooks.PlayerDisableWeaponsOnVehicle() => w.PlayerDisableWeaponsOnVehicle();
    }

    /// <summary>One local player: the key latch, the bridge, the production builder and the real weapon PM.</summary>
    sealed class PmRig
    {
        public readonly WeaponInputTests.StubDefs Defs = new();
        public readonly ClientKbuttons Kb = new(new WeaponInputTests.Host());
        public readonly T6UserCmdBuilder Builder = new();
        public readonly T6Pmove Pm;
        readonly Hooks hooks;
        readonly LaneHTests.HEnv env = new();
        int time = 1000;

        public PmRig()
        {
            var host = new T6PmoveHost(new T6WeaponPmoveWorld(new NullWorld(), Defs), new T6MovementDvars());
            host.AttachWeapons(Defs, new T6WeaponDvars());
            hooks = new Hooks(host);
            Pm = new T6Pmove
            {
                Ps = { ViewHeightTarget = 60, ViewHeightCurrent = 60f, GroundEntityNum = 0x3fe, CommandTime = 1000, ClientNum = 3 },
                Cmd = new T6UserCmd { ServerTime = 1050 },
                Handler = 1,
                Tracemask = 0x2818011,
            };
            T6PlayerHull.SetStanding(Pm);
            T6PlayerState ps = Pm.Ps;
            ps.WeaponData = 1u;
            ps.OtherFlags = 4;   // the server's "ADS allowed" (PM_IsAdsAllowed reads otherFlags & 4)
            ps.HeldWeapons[0].Weapon = 1u;
            ps.HeldWeapons[1].Weapon = 2u;
            ps.AmmoInClip[0] = 30; ps.AmmoNotInClip[0] = 90;
            ps.AmmoInClip[1] = 30; ps.AmmoNotInClip[1] = 60;
            Builder.ResetInput(ps);
        }

        /// <summary>One client frame: the bindings' input becomes the usercmd, the shared PM runs it.</summary>
        public T6UserCmd Frame()
        {
            var (bits, weapon) = T6ClientCommandBridge.Map(Kb.TakeCommandInput());
            time += 50;
            T6UserCmd cmd = Builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, false, bits, weapon),
                time, false, Pm.Ps, Defs);
            Pm.Cmd = cmd.Copy();
            T6PmoveDriver.Pmove1(Pm, hooks, env);
            return cmd;
        }

        /// <summary>Runs frames (no new input) until <paramref name="done"/> holds, at most 40.</summary>
        public bool Settle(Func<bool> done)
        {
            for (int i = 0; i < 40; ++i)
            {
                Frame();
                if (done())
                    return true;
            }
            return false;
        }
    }
}
