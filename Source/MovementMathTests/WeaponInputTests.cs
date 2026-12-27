using T6.Content.LuiCod;
using T6.Game;

// Weapon-input end-to-end checks: the retail client's key bindings -> the host key latch (ClientKbuttons, the same code the
// plugin's LuiCodHost runs) -> the game's bridge -> the production T6UserCmdBuilder -> the shared PM (T6PmoveDriver.Pmove1 /
// T6PmoveSingle.Run). The retail expectations are not re-derived from the port's own tables: the kbutton -> button_bits table,
// the IN_KeyDown / IN_KeyUp multi-key traces, the IN_ToggleADS vectors and the CL_KeyMove ADS truth table are the output of the
// retail client's own bytes (E:\GudStuff\t6mp.exe, sha256 7abd1a53...a8752) emulated in isolation (Unicorn; scripts and raw
// output in the port's evidence notes): CL_CmdButtons 007e6d20, IN_KeyDown 007e5890, IN_KeyUp 007e58d0, IN_ToggleADS 007e64a0,
// CL_KeyMove 007e6a80. Nothing here launches retail or the game.
//
// Not covered here (needs the weapon PM closure this project does not compile, see the BUILD_REQUEST / ledger): the weapon
// state machine's own reaction to a selection (T6PmWeaponChange). The selection tests assert the usercmd fields the shared
// predicate reads (ps.WeaponData != cmd.WeaponData, CheckForChangeWeapon 008687b0 / lines T6PmWeaponChange.cs:123/204/259/444).
static class WeaponInputTests
{
    // CL_ExecBinding bindings (g_bindCommands order).
    const int ATTACK1 = 1, ATTACK0 = 2, MELEE1 = 3, FRAG1 = 5, SMOKE1 = 7, BREATH_SPRINT1 = 9, BREATH_SPRINT0 = 10,
        USERELOAD1 = 11, SPEED_THROW1 = 13, SPEED_THROW0 = 14, TOGGLEADS_THROW1 = 15, TOGGLEADS_THROW0 = 16,
        ACTIONSLOT11 = 17, STANCE1 = 31, GOSTAND1 = 33, GOSTAND0 = 34, VEHICLEATTACK1 = 53, GAS1 = 47, GAS0 = 48,
        PRONE1 = 91, LEANLEFT1 = 0x63, LEANLEFT0 = 0x64, TALK1 = 0x67, WEAPNEXTINVENTORY1 = 45, WEAPNEXTINVENTORY0 = 46,
        WEAPNEXT = 106, INVENTORY = 110, WEAPPREV = 111, CENTERVIEW = 112, TOGGLEADS = 117, LEAVEADS = 118,
        ACTIVATE1 = 87, RELOAD1 = 89, HOLDBREATH1 = 85, MELEE_ZOOM1 = 41, TOGGLEMENU = 105;

    // Retail CL_CmdButtons (007e6d20) output per active kbutton, from the retail bytes under Unicorn: kb index -> (word0, word1).
    // Every other kb index (0-9, 11-16, 32-34, 44) produces nothing.
    static readonly Dictionary<int, (uint W0, uint W1)> RetailCmdButtons = new()
    {
        [10] = (0x200000, 0), [17] = (0x80000000, 0), [18] = (0x40000, 0), [19] = (0x20000, 0), [20] = (0x10000, 0),
        [21] = (0, 0x10), [22] = (0x20000000, 0), [23] = (0x10000000, 0), [24] = (0x8000000, 0), [25] = (0x4000000, 0),
        [26] = (0x2000000, 0), [27] = (0x1000000, 0), [28] = (0x800000, 0), [29] = (0x400000, 0), [30] = (0x80, 0),
        [31] = (0, 2), [35] = (0x200, 0), [36] = (0x100, 0), [37] = (8, 0), [38] = (0, 0x20000000), [39] = (0, 0x10000000),
        [40] = (0, 0x8000000), [41] = (0, 0x4000000), [42] = (0, 1), [43] = (0, 0x2000000),
    };

    // Retail CL_ExecBinding (004a5a20, jump table 004a6810): down binding -> the playersKb indices it presses (decimal).
    // The release binding is down + 1 and releases the same buttons.
    static readonly (int Down, int[] Kbs)[] RetailBindings =
    new (int Down, int[] Kbs)[]
    {
        (1, new[] { 17 }), (3, new[] { 22 }), (5, new[] { 19 }), (7, new[] { 20 }), (9, new[] { 18, 32 }), (11, new[] { 25 }), (13, new[] { 9, 30 }), (15, new[] { 30 }), (31, new[] { 31 }),
        (33, new[] { 12, 10 }), (35, new[] { 15 }), (37, new[] { 16 }), (39, new[] { 14 }), (41, new[] { 22 }), (49, new[] { 35 }), (51, new[] { 36 }), (53, new[] { 38 }),
        (55, new[] { 39 }), (57, new[] { 42 }), (59, new[] { 40 }), (61, new[] { 41 }), (63, new[] { 37 }), (65, new[] { 2 }), (67, new[] { 3 }), (69, new[] { 6 }), (71, new[] { 7 }), (73, new[] { 11 }),
        (75, new[] { 0 }), (77, new[] { 1 }), (79, new[] { 4 }), (81, new[] { 5 }), (83, new[] { 8 }), (85, new[] { 18 }), (87, new[] { 23 }), (89, new[] { 24 }), (91, new[] { 28 }), (95, new[] { 32 }),
        (0x63, new[] { 26 }), (0x65, new[] { 27 }),
    };

    // Retail IN_KeyDown / IN_KeyUp op traces on one button (kb 17): per op, whether CL_CmdButtons reports the button after it.
    // D = key down, U = key up, T = no event (a command is taken after every op).
    static readonly (string Name, string Ops, int[] Retail)[] RetailKeyTraces =
    new (string Name, string Ops, int[] Retail)[]
    {
        ("basic", "D5 T U5 T", new[] { 1, 1, 0, 0 }),
        ("tap", "D5 U5 T T", new[] { 1, 0, 0, 0 }),
        ("two keys", "D5 D6 T U5 T U6 T", new[] { 1, 1, 1, 1, 1, 0, 0 }),
        ("two keys, other order", "D5 D6 U6 T U5 T", new[] { 1, 1, 1, 1, 0, 0 }),
        ("third key ignored", "D5 D6 D7 T U7 T U5 T U6 T", new[] { 1, 1, 1, 1, 1, 1, 1, 1, 0, 0 }),
        ("release of an unknown key", "D5 U9 T U5 T", new[] { 1, 1, 1, 0, 0 }),
        ("repeat of a held key", "D5 D5 T U5 T", new[] { 1, 1, 1, 0, 0 }),
        ("slots reused", "D5 D6 U5 T D7 T U6 T U7 T", new[] { 1, 1, 1, 1, 1, 1, 1, 1, 0, 0 }),
    };

    // Retail IN_ToggleADS (007e64a0): the toggle flag after each kb 0x1e value, at connectionState 10 / 5 / 6.
    static readonly float[] ToggleValues = { 0.05f, 0.1f, 1.0f, 1.0f, 0.0f, 1.0f, 0.0999f, 0.1f, 0.0f, 0.2f };
    static readonly int[] RetailToggle10 = { 0, 1, 1, 1, 1, 0, 0, 1, 1, 0 };
    static readonly int[] RetailToggle5 = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };

    // Retail CL_CmdButtons analog gas row (kb 0x22 value -> word 0).
    static readonly (float Value, uint W0)[] RetailGas =
    new (float Value, uint W0)[]
    {
        (0.0f, 0), (0.14f, 0), (0.15f, 0x1000), (0.3f, 0x800), (0.5f, 0x1800), (0.72f, 0x1400), (0.99f, 0xc00), (1.0f, 0x1c00),
    };

    public static void Run()
    {
        int checks = 0;
        void Check(string label, bool condition)
        {
            ++checks;
            if (!condition) throw new Exception("WeaponInput: " + label);
        }

        Check("new command has no auto-melee target", new T6UserCmd().MeleeChargeEnt == 0x3ff);
        Check("input builder preserves no-target sentinel", new T6UserCmdBuilder().Build(default, 10, false).MeleeChargeEnt == 0x3ff);
        // ---- 1. bindings -> kbuttons -> button_bits against the retail bytes ----
        foreach (var (down, kbs) in RetailBindings)
        {
            var rig = new Rig();
            Check($"binding {down} is a kbutton binding", !rig.Kb.ExecBinding(down, 1, 1f));
            ClientCommandInput took = rig.Kb.TakeCommandInput();
            (uint w0, uint w1) = Expected(kbs);
            Check($"binding {down} press -> retail words (got {took.Word0:x}/{took.Word1:x}, want {w0:x}/{w1:x})",
                took.Word0 == w0 && took.Word1 == w1);
            Check($"binding {down} stays held while the key is down",
                rig.Kb.TakeCommandInput() is { } held && held.Word0 == w0 && held.Word1 == w1);
            Check($"binding {down + 1} is a kbutton binding", !rig.Kb.ExecBinding(down + 1, 1, 0f));
            took = rig.Kb.TakeCommandInput();
            Check($"binding {down} release clears it", took.Word0 == 0 && took.Word1 == 0);
        }

        // ---- 2. IN_KeyDown / IN_KeyUp traces (two keys per button, the pressed latch) against the retail bytes ----
        foreach (var (name, ops, retail) in RetailKeyTraces)
        {
            var rig = new Rig();
            var got = new List<int>();
            foreach (string op in ops.Split(' '))
            {
                if (op[0] == 'D')
                    rig.Kb.ExecBinding(ATTACK1, op[1] - '0', 1f);
                else if (op[0] == 'U')
                    rig.Kb.ExecBinding(ATTACK0, op[1] - '0', 0f);
                got.Add((rig.Kb.TakeCommandInput().Word0 & 0x80000000u) != 0 ? 1 : 0);
            }
            Check($"key trace '{name}' (got {string.Join(',', got)}, retail {string.Join(',', retail)})", got.SequenceEqual(retail));
        }

        // ---- 3. IN_ToggleADS thresholds and the connection gate against the retail bytes ----
        foreach (var (connection, retail) in new[] { (10, RetailToggle10), (5, RetailToggle5), (6, RetailToggle10) })
        {
            var rig = new Rig { Host = { ConnectionState = connection } };
            var got = new List<int>();
            foreach (float value in ToggleValues)
            {
                rig.Kb.ExecBinding(TOGGLEADS_THROW1, 1, value);
                got.Add(rig.Kb.TakeCommandInput().ToggleAds ? 1 : 0);
            }
            Check($"IN_ToggleADS at connectionState {connection} (got {string.Join(',', got)})", got.SequenceEqual(retail));
        }

        // ---- 4. the analog gas row (CL_UpdateCmdButton) against the retail bytes ----
        foreach (var (value, w0) in RetailGas)
        {
            var rig = new Rig();
            rig.Kb.ExecBinding(GAS1, 1, value);
            uint got = rig.Kb.TakeCommandInput().Word0;
            Check($"gas {value} -> {got:x} (retail {w0:x})", got == w0);
        }

        // ---- 5. CL_KeyMove's ADS request truth table through the builder (retail: 0x100000 iff kb9 == !toggle) ----
        foreach (bool kb9 in new[] { false, true })
            foreach (bool toggle in new[] { false, true })
            {
                uint want = kb9 != toggle ? T6WeaponButtons.AdsRequest : 0u;
                var cmd = new T6UserCmdBuilder().Build(
                    new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, false, 0,
                        new T6WeaponControls(0, kb9, toggle, 0, false, null, 0)), 100, false);
                Check($"ADS request kb9={kb9} toggle={toggle}", (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) == want);
            }

        // ---- 6. ADS through bindings and the builder (the PM's reaction is WeaponInputPmTests, over the real weapon PM) ----
        {
            var rig = new Rig { RunPm = false };
            T6UserCmd cmd = rig.Frame();
            Check("no ADS key: no request", (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) == 0);
            rig.Kb.ExecBinding(SPEED_THROW1, 1, 1f);
            cmd = rig.Frame();
            Check("+speed_throw: request + ADS hold bits reach the command",
                (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) != 0 && (cmd.ButtonBits0 & 0x80u) != 0);
            cmd = rig.Frame();
            Check("+speed_throw held: stays", (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) != 0);
            rig.Kb.ExecBinding(SPEED_THROW0, 1, 0f);
            cmd = rig.Frame();
            Check("-speed_throw: request gone", (cmd.ButtonBits0 & (T6WeaponButtons.AdsRequest | 0x80u)) == 0);

            // toggleads: the flag (clients+0x44) requests ADS with no key held; a second press drops it.
            rig.Kb.ExecBinding(TOGGLEADS, 1, 1f);
            cmd = rig.Frame();
            Check("toggleads on: request without a held key",
                (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) != 0 && (cmd.ButtonBits0 & 0x80u) == 0);
            rig.Kb.ExecBinding(SPEED_THROW1, 1, 1f);
            cmd = rig.Frame();
            Check("+speed_throw clears the toggle and keeps the request", rig.Kb.ToggleAdsFlag == false &&
                (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) != 0);
            rig.Kb.ExecBinding(SPEED_THROW0, 1, 0f);
            rig.Kb.ExecBinding(TOGGLEADS, 1, 1f);
            rig.Kb.ExecBinding(TOGGLEADS, 1, 1f);
            cmd = rig.Frame();
            Check("toggleads twice: off again", (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) == 0);
            rig.Kb.ExecBinding(TOGGLEADS, 1, 1f);
            rig.Kb.ExecBinding(LEAVEADS, 1, 1f);
            cmd = rig.Frame();
            Check("leaveads clears the toggle", (cmd.ButtonBits0 & T6WeaponButtons.AdsRequest) == 0);
        }

        // ---- 7. +attack through bindings, builder and the shared PM (PmoveSingle raises the fire eFlag) ----
        {
            var rig = new Rig();
            T6UserCmd cmd = rig.Frame();
            Check("idle: no attack", (cmd.ButtonBits0 & T6ButtonBits.Attack) == 0 && (rig.Pm.Ps.EFlags & 0x40) == 0);
            rig.Kb.ExecBinding(ATTACK1, 1, 1f);
            cmd = rig.Frame();
            // Retail chain (RETAIL_CHAIN_ORACLE.json: retail CL_CmdButtons -> retail PmoveSingle fire block): the attack
            // button is word 0 = 0x80000000 and the PM reads its sign bit to raise eFlags 0x40.
            Check("+attack is exactly the retail word 0x80000000", cmd.ButtonBits0 == 0x80000000u);
            Check("+attack reaches the command and the PM fire eFlag", (cmd.ButtonBits0 & T6ButtonBits.Attack) != 0 &&
                (rig.Pm.Ps.EFlags & 0x40) != 0);
            cmd = rig.Frame();
            Check("+attack held across commands", (cmd.ButtonBits0 & T6ButtonBits.Attack) != 0 && (rig.Pm.Ps.EFlags & 0x40) != 0);
            rig.Kb.ExecBinding(ATTACK0, 1, 0f);
            cmd = rig.Frame();
            Check("-attack: released", (cmd.ButtonBits0 & T6ButtonBits.Attack) == 0 && (rig.Pm.Ps.EFlags & 0x40) == 0);
            // A tap that goes down and up between two commands still fires exactly one command (the pressed latch).
            rig.Kb.ExecBinding(ATTACK1, 1, 1f);
            rig.Kb.ExecBinding(ATTACK0, 1, 0f);
            cmd = rig.Frame();
            Check("tap between commands fires once", (cmd.ButtonBits0 & T6ButtonBits.Attack) != 0 && (rig.Pm.Ps.EFlags & 0x40) != 0);
            cmd = rig.Frame();
            Check("tap does not repeat", (cmd.ButtonBits0 & T6ButtonBits.Attack) == 0 && (rig.Pm.Ps.EFlags & 0x40) == 0);
            // Two keys on one button: released one by one.
            rig.Kb.ExecBinding(ATTACK1, 5, 1f);
            rig.Kb.ExecBinding(ATTACK1, 6, 1f);
            rig.Frame();
            rig.Kb.ExecBinding(ATTACK0, 5, 0f);
            cmd = rig.Frame();
            Check("one of two keys released: still firing", (cmd.ButtonBits0 & T6ButtonBits.Attack) != 0);
            rig.Kb.ExecBinding(ATTACK0, 6, 0f);
            cmd = rig.Frame();
            Check("both keys released: stops", (cmd.ButtonBits0 & T6ButtonBits.Attack) == 0);
            Check("edge tracked", !rig.Kb.AttackEdgeDetected);
            rig.Kb.ExecBinding(ATTACK1, 1, 1f);
            Check("edge set on down", rig.Kb.AttackEdgeDetected);
        }

        // ---- 8. the other weapon buttons through the builder, with lean and the dive/stance lane untouched ----
        {
            foreach (var (binding, mask) in new[] { (MELEE1, 0x20000000u), (FRAG1, 0x20000u), (SMOKE1, 0x10000u), (ACTIVATE1, 0x10000000u),
                         (RELOAD1, 0x8000000u), (USERELOAD1, 0x4000000u), (HOLDBREATH1, 0x40000u), (MELEE_ZOOM1, 0x20000000u),
                         (LEANLEFT1, T6ButtonBits.LeanNegative) })
            {
                var rig = new Rig { RunPm = false };
                rig.Kb.ExecBinding(binding, 1, 1f);
                T6UserCmd cmd = rig.Frame();
                Check($"binding {binding} reaches the command as 0x{mask:x}", (cmd.ButtonBits0 & mask) == mask);
            }

            // Word 1 reaches the command and coexists with the dive button the stance machine owns (w1 0x80000).
            var wrig = new Rig();
            wrig.Kb.ExecBinding(VEHICLEATTACK1, 1, 1f);
            var (bits, weapon) = T6ClientCommandBridge.Map(wrig.Kb.TakeCommandInput());
            Check("word 1 passes the bridge", weapon.Word1 == 0x20000000u && bits == 0);
            var builder = new T6UserCmdBuilder();
            T6UserCmd dive = builder.Build(new T6InputSample(0, 0, 0, 0, true, false, false, false, false, false, true, bits | T6ButtonBits.Attack,
                weapon), 0, true);
            Check("dive + word 1 coexist", (dive.ButtonBits1 & T6ButtonBits.Dive) != 0 && (dive.ButtonBits1 & 0x20000000u) != 0 &&
                dive.ButtonBits1 == (T6ButtonBits.Dive | 0x20000000u));
            Check("dive keeps the prone request and the attack bit", (dive.ButtonBits0 & T6ButtonBits.Prone) != 0 &&
                (dive.ButtonBits0 & T6ButtonBits.Attack) != 0 && (dive.ButtonBits0 & T6ButtonBits.Crouch) == 0);
            T6UserCmd plain = new T6UserCmdBuilder().Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, false, 0, weapon), 0, false);
            Check("without the dive request word 1 carries no dive button", plain.ButtonBits1 == 0x20000000u);

            // The stance kbuttons never reach the command (single stance owner): +gostand / +prone / +stance.
            var srig = new Rig { RunPm = false };
            srig.Kb.ExecBinding(GOSTAND1, 1, 1f);
            srig.Kb.ExecBinding(PRONE1, 2, 1f);
            srig.Kb.ExecBinding(STANCE1, 3, 1f);
            ClientCommandInput stance = srig.Kb.TakeCommandInput();
            Check("raw stance kbuttons are latched (+jump 0x200000, +prone 0x800000, +stance w1 2)",
                (stance.Word0 & 0xa00000u) == 0xa00000u && (stance.Word1 & 2u) == 2u);
            srig.Kb.ExecBinding(GOSTAND1, 1, 1f);
            srig.Kb.ExecBinding(PRONE1, 2, 1f);
            srig.Kb.ExecBinding(STANCE1, 3, 1f);
            T6UserCmd stanceCmd = srig.Frame();
            Check("the bridge keeps the stance bits out of the command",
                (stanceCmd.ButtonBits0 & (T6ButtonBits.Jump | T6ButtonBits.Prone | T6ButtonBits.Crouch | T6ButtonBits.StanceHeld)) == 0 &&
                (stanceCmd.ButtonBits1 & 2u) == 0);
        }

        // ---- 9. +gostand (004a5e91): kb 10 only when the preferred stance is stand ----
        {
            var rig = new Rig();
            rig.Host.PreferredStanceIsStand = true;
            rig.Kb.ExecBinding(GOSTAND1, 1, 1f);
            Check("+gostand from stand presses jump", rig.Kb.TakeCommandInput().Word0 == 0x200000u);
            rig.Kb.ExecBinding(GOSTAND0, 1, 0f);
            rig.Kb.TakeCommandInput();
            rig.Host.PreferredStanceIsStand = false;
            rig.Kb.ExecBinding(GOSTAND1, 1, 1f);
            Check("+gostand from crouch/prone does not press jump", rig.Kb.TakeCommandInput().Word0 == 0u);
        }

        // ---- 10. weapon selection: bindings -> requests -> builder -> usercmd weapon field ----
        {
            var defs = new StubDefs();
            var rig = new Rig { Defs = defs, RunPm = false };
            T6PlayerState ps = ArmedPlayer();
            rig.Pm.Ps.WeaponData = ps.WeaponData;
            for (int i = 0; i < ps.HeldWeapons.Length; ++i)
                rig.Pm.Ps.HeldWeapons[i].Weapon = ps.HeldWeapons[i].Weapon;
            rig.Pm.Ps.OffHandWeaponData = 5u;
            rig.Pm.Ps.InventoryWeapon = 3u;
            rig.Builder.ResetInput(rig.Pm.Ps);
            T6UserCmd cmd = rig.Frame();
            Check("spawn seeds the select from the playerState", cmd.WeaponData == 1u && cmd.OffHandWeapon == 5u);
            Check("lastWeaponAltModeSwitch is 0 for a plain weapon", cmd.LastWeaponAltModeSwitch == 0u);

            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            cmd = rig.Frame();
            Check("weapnext selects the next primary", cmd.WeaponData == 2u && rig.Pm.Ps.WeaponData != cmd.WeaponData);
            rig.Pm.Ps.WeaponData = 2u;   // the weapon state machine's switch (T6PmWeaponChange) is outside this project's closure
            cmd = rig.Frame();
            Check("select persists after the PM switched", cmd.WeaponData == 2u);
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            cmd = rig.Frame();
            Check("two weapnext presses between commands cycle twice (3 then wraps to 1)", cmd.WeaponData == 1u);
            rig.Kb.ExecBinding(WEAPPREV, 1, 1f);
            cmd = rig.Frame();
            Check("weapprev walks back (skipping offhand / killstreak / altmode)", cmd.WeaponData == 3u);
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            rig.Kb.ExecBinding(WEAPPREV, 1, 1f);
            cmd = rig.Frame();
            Check("next + prev cancel", cmd.WeaponData == 3u);

            // CG_SelectInventoryWeapon (0042ce50) over 00622ef0: the weapon in hand (ps.weapon) is never requested, even
            // while the select already points elsewhere; a handled request starts the 250 ms action slot interval.
            rig.Pm.Ps.InventoryWeapon = 2u;
            rig.Kb.ExecBinding(INVENTORY, 1, 1f);
            cmd = rig.Frame();
            Check("inventory on the weapon in hand makes no request", cmd.WeaponData == 3u);
            rig.Pm.Ps.WeaponData = 3u;   // the PM switched to the select (T6PmWeaponChange is outside this project's closure)
            rig.Kb.ExecBinding(INVENTORY, 1, 1f);
            cmd = rig.Frame();
            Check("inventory selects the predicted inventoryWeapon", cmd.WeaponData == 2u);
            rig.Pm.Ps.InventoryWeapon = 9u;
            rig.Kb.ExecBinding(INVENTORY, 1, 1f);
            cmd = rig.Frame();
            Check("an unheld inventory weapon changes nothing", cmd.WeaponData == 2u);

            // +weapnext_inventory: the press arms, the release cycles forward once (007e6430 / 007e6460).
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY1, 1, 1f);
            cmd = rig.Frame();
            Check("+weapnext_inventory held: no cycle yet", cmd.WeaponData == 2u);
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY0, 1, 0f);
            cmd = rig.Frame();
            Check("-weapnext_inventory cycles forward", cmd.WeaponData == 3u);
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY0, 1, 0f);
            cmd = rig.Frame();
            Check("a release without its press does nothing", cmd.WeaponData == 3u);
            rig.Host.ConnectionState = 5;
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY1, 1, 1f);
            rig.Host.ConnectionState = 10;
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY0, 1, 0f);
            cmd = rig.Frame();
            Check("the press is ignored below connectionState 6", cmd.WeaponData == 3u);

            // lastInput (CL_FinishMove copies clientGameStates.lastInput).
            rig.Host.LastInput = 1;
            cmd = rig.Frame();
            Check("lastInput reaches the command", cmd.LastInput == 1);

            // Server-forced selection (reliable command 'h', CG_ServerCommand 007d09a1): retargets the select to a weapon the
            // snapshot's playerState holds, so the next usercmd asks for it; a weapon it does not hold is ignored.
            var snapshot = ArmedPlayer();
            rig.Builder.Weapons.ServerSelectWeapon(2u, snapshot, defs);
            cmd = rig.Frame();
            Check("'h' retargets the select to a held weapon", cmd.WeaponData == 2u);
            rig.Builder.Weapons.ServerSelectWeapon(9u, snapshot, defs);
            Check("'h' for a weapon the snapshot does not hold is ignored", rig.Frame().WeaponData == 2u);
            rig.Builder.Weapons.ServerSelectWeapon(5u, snapshot, defs);
            Check("'h' for an offhand-class weapon does not select it", rig.Frame().WeaponData == 2u);
            rig.Builder.Weapons.ServerEquipOffHand(5u, defs);
            Check("0x5c equips an offhand-class weapon", rig.Frame().OffHandWeapon == 5u);
            rig.Builder.Weapons.ServerEquipOffHand(2u, defs);
            Check("0x5c ignores a weapon without an offhand class", rig.Frame().OffHandWeapon == 5u);
            rig.Builder.Weapons.ServerEquipOffHand(0u, defs);
            Check("0x5c with no weapon clears the equipped offhand", rig.Frame().OffHandWeapon == 0u);
            rig.Builder.Weapons.ServerSelectWeapon(2u, snapshot, defs);
            Check("selecting the weapon already selected is a no-op", rig.Frame().WeaponData == 2u);

            // The special paths are ported (830f50e17, the cgame weapon selection owner): an action slot of no type presses
            // its word-1 button only (CG_ActionSlotDown 0042e6b0); a carried killstreak weapon is selected and the primary
            // in hand becomes the latest primary (CG_SelectWeaponIndex 0053a7d0); an alt-mode weapon whose alt record
            // (007e2170) cannot be made is not selected.
            rig.Kb.ExecBinding(ACTIONSLOT11, 1, 1f);
            cmd = rig.Frame();
            Check("action slot 1 (no slot type) presses word-1 button 0x40000 and keeps the select",
                cmd.ButtonBits1 == 0x40000u && cmd.ButtonBits0 == 0u && cmd.WeaponData == 2u);
            var killstreakSelect = new T6WeaponSelectState();
            Check("a carried killstreak weapon is selected, the primary in hand becomes the latest primary",
                killstreakSelect.SelectWeapon(6u, ArmedPlayer(), defs) && killstreakSelect.WeaponSelect == 6u && killstreakSelect.WeaponLatestPrimary == 1u);
            var altSelect = new T6WeaponSelectState();
            Check("an alt-mode weapon without its alt record is not selected", !altSelect.SelectWeapon(4u, ArmedPlayer(), defs) && altSelect.WeaponSelect == 0u);
            bool trapped = false;
            var noDefs = new Rig { RunPm = false };
            noDefs.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            try { noDefs.Frame(); }
            catch (T6WeaponTrap) { trapped = true; }
            Check("a selection request without definitions traps instead of vanishing", trapped);

            // An alt-mode weapon as the select with no recorded lastWeaponForAlt slot: CG_GetLastWeaponForAlt (004760b0) reads 0.
            var altRig = new Rig { Defs = defs, RunPm = false };
            altRig.Pm.Ps.WeaponData = 4u;
            altRig.Pm.Ps.HeldWeapons[0].Weapon = 4u;
            altRig.Builder.ResetInput(altRig.Pm.Ps);
            cmd = altRig.Frame();
            Check("an alt-mode select with no alt record sends lastWeaponAltModeSwitch 0", cmd.WeaponData == 4u && cmd.LastWeaponAltModeSwitch == 0u);
        }

        // ---- 11. UI focus gate, CL_ClearKeys, session reset, host command fallthrough ----
        {
            var rig = new Rig();
            rig.Host.InGame = false;
            Check("out of game: the attack binding is swallowed (no host command)", !rig.Kb.ExecBinding(ATTACK1, 1, 1f));
            Check("out of game: no button latched", rig.Kb.TakeCommandInput().Word0 == 0);
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            Check("out of game: no selection request", rig.Kb.TakeCommandInput().CycleSteps == 0);
            Check("out of game: +talk is exempt from the gate", !rig.Kb.ExecBinding(TALK1, 1, 1f));
            rig.Host.InGame = true;
            Check("a non-kbutton binding falls through to the host's command system", rig.Kb.ExecBinding(TOGGLEMENU, 1, 1f));

            // A key held when the UI takes over (LUI lock -> CL_ClearKeys): the button clears at once, nothing sticks.
            rig.Kb.ExecBinding(ATTACK1, 1, 1f);
            rig.Kb.ExecBinding(SPEED_THROW1, 2, 1f);
            rig.Kb.ExecBinding(TOGGLEADS, 3, 1f);
            Check("held before the lock", rig.Kb.TakeCommandInput().Word0 == (0x80000000u | 0x80u));
            rig.Kb.CL_ClearKeys();
            ClientCommandInput cleared = rig.Kb.TakeCommandInput();
            Check("CL_ClearKeys releases every button and the attack edge", cleared.Word0 == 0 && cleared.Word1 == 0 && !cleared.AdsKeyActive &&
                !rig.Kb.AttackEdgeDetected);
            Check("CL_ClearKeys leaves the toggle-ADS flag (clients+0x44) alone, as retail", cleared.ToggleAds);
            // A late key-up for a key that was cleared does nothing.
            rig.Kb.ExecBinding(ATTACK0, 1, 0f);
            Check("a stale release after a clear is harmless", rig.Kb.TakeCommandInput().Word0 == 0);

            // A new session (connect / reconnect): the key state and the input-owned fields reset together.
            rig.Kb.ExecBinding(ATTACK1, 1, 1f);
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            rig.Kb.ExecBinding(INVENTORY, 1, 1f);
            rig.Kb.ExecBinding(ACTIONSLOT11, 1, 1f);
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY1, 4, 1f);
            rig.Kb.ResetSession();
            ClientCommandInput fresh = rig.Kb.TakeCommandInput();
            Check("a new session starts clean", fresh == new ClientCommandInput(0, 0, false, false, 0, false, -1, 0));
            rig.Kb.ExecBinding(WEAPNEXTINVENTORY0, 4, 0f);
            Check("an armed +weapnext_inventory does not survive the session", rig.Kb.TakeCommandInput().CycleSteps == 0);

            // Taking consumes the requests: one command carries a request once.
            rig.Kb.ExecBinding(WEAPNEXT, 1, 1f);
            Check("a request is delivered", rig.Kb.TakeCommandInput().CycleSteps == 1);
            Check("and consumed", rig.Kb.TakeCommandInput().CycleSteps == 0);

            // The menu bit and the lean counter.
            rig.Host.CommandMenuOpen = true;
            Check("menu open sets button 2 (w0 4)", (rig.Kb.TakeCommandInput().Word0 & 4u) == 4u);
            rig.Host.CommandMenuOpen = false;
            int before = rig.Kb.LeanCount;
            rig.Kb.ExecBinding(LEANLEFT1, 1, 1f);
            Check("lean count increments while cl_leanCountMin != 0", rig.Kb.LeanCount == before + 1);
            rig.Host.LeanCountEnabled = false;
            rig.Kb.ExecBinding(LEANLEFT0, 1, 0f);
            rig.Kb.ExecBinding(LEANLEFT1, 1, 1f);
            Check("and not otherwise", rig.Kb.LeanCount == before + 1);

            // Loud traps, never silent: centerview, +breath_sprint with ADS held.
            bool trapped = false;
            try { rig.Kb.ExecBinding(CENTERVIEW, 1, 1f); }
            catch (T6WeaponTrap) { trapped = true; }
            Check("centerview traps", trapped);
            var adsRig = new Rig();
            adsRig.Kb.ExecBinding(SPEED_THROW1, 1, 1f);
            trapped = false;
            try { adsRig.Kb.ExecBinding(BREATH_SPRINT1, 2, 1f); }
            catch (T6WeaponTrap) { trapped = true; }
            Check("+breath_sprint with ADS held traps", trapped);
        }

        // ---- 12. reconnect on the game side: the builder reseeds the select and forgets the old session ----
        {
            var defs = new StubDefs();
            var rig = new Rig { Defs = defs, RunPm = false };
            rig.Pm.Ps.WeaponData = 2u;
            rig.Pm.Ps.HeldWeapons[0].Weapon = 1u;
            rig.Pm.Ps.HeldWeapons[1].Weapon = 2u;
            rig.Builder.ResetInput(rig.Pm.Ps);
            Check("connect seeds weapon 2", rig.Frame().WeaponData == 2u);
            T6PlayerState reborn = new() { WeaponData = 3u, OffHandWeaponData = 5u };
            reborn.HeldWeapons[0].Weapon = 3u;
            reborn.HeldWeapons[1].Weapon = 5u;
            rig.Builder.ResetInput(reborn);
            Check("reset without a player state clears the select", new T6UserCmdBuilder().Build(default, 10, false).WeaponData == 0u);
            T6UserCmd cmd = rig.Builder.Build(default, 1500, false, reborn, defs);
            Check("a reset reseeds weapon and offhand from the new player state", cmd.WeaponData == 3u && cmd.OffHandWeapon == 5u);
        }

        // Independent outputs from the actual client0068d460 routine. Only its
        // external definition/clip/pool accessors were fixtures; the native slot
        // scan and zero-sentinel dedup ran unchanged (build/t6-ammo-reserve-native.json).
        {
            var defs = new StubDefs();
            for (uint w = 1; w <= 3; ++w) defs.Def(w).iSharedAmmoCapIndex = 0;
            var ps = new T6PlayerState();
            ps.HeldWeapons[0].Weapon = 1;
            ps.AmmoNotInClip[0] = 70; ps.AmmoInClip[0] = 8;
            Check("native shared cap omits mapped slot zero", T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, ps, 1) == 0);
            ps.HeldWeapons[1].Weapon = 2; ps.HeldWeapons[2].Weapon = 3;
            ps.AmmoNotInClip[1] = 20; ps.AmmoNotInClip[2] = 90;
            ps.AmmoInClip[1] = 6; ps.AmmoInClip[2] = 7;
            defs.Def(3).bClipOnly = true;
            Check("native shared cap sums pool and clip independently", T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, ps, 1) == 27);
            defs.Def(2).iSharedAmmoCapIndex = 1;
            Check("native shared cap excludes other groups", T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, ps, 1) == 7);
            defs.Def(2).iSharedAmmoCapIndex = 0;
            ps.HeldWeapons[2].Weapon = 2;
            Check("native shared cap counts duplicate pool once", T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, ps, 1) == 20);
            defs.Def(1).iSharedAmmoCapIndex = -1;
            Check("native nonshared reserve includes pool slot zero", T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, ps, 1) == 70);
            defs.Def(1).bClipOnly = true;
            Check("native nonshared clipOnly reserve uses clip", T6BgWeaponsAmmo.GetTotalAmmoReserve(defs, ps, 1) == 8);
        }

        // ---- 13. Engine keybind isolation & action-slot 1..4 / Zombies / MP scorestreak dispatch ----
        {
            // Non-IMC_Character keys (1..5, Escape, R, E, F, G, Q, V, Tab) must be consumed so Ferrite's
            // legacy KeyBindingSystem never fires 'slot1', 'slot3', 'cancelselect', etc.
            foreach (int k in new[] {
                Ferrite.Managed.Keys.D1, Ferrite.Managed.Keys.D2, Ferrite.Managed.Keys.D3, Ferrite.Managed.Keys.D4,
                Ferrite.Managed.Keys.D5, Ferrite.Managed.Keys.Escape, Ferrite.Managed.Keys.Tab,
                Ferrite.Managed.Keys.Q, Ferrite.Managed.Keys.E, Ferrite.Managed.Keys.R,
                Ferrite.Managed.Keys.F, Ferrite.Managed.Keys.G, Ferrite.Managed.Keys.V })
            {
                Check($"non-character key {k} is consumed when LUI declines it",
                    T6.Content.T6ContentPlugin.ShouldConsumeEngineKey(k, luiConsumed: false));
            }
            // IMC_Character movement/stance keys pass through during gameplay, and are consumed when LUI owns input.
            foreach (int k in new[] {
                Ferrite.Managed.Keys.W, Ferrite.Managed.Keys.A, Ferrite.Managed.Keys.S, Ferrite.Managed.Keys.D,
                Ferrite.Managed.Keys.Space, Ferrite.Managed.Keys.C,
                Ferrite.Managed.Keys.LeftControl, Ferrite.Managed.Keys.LeftShift })
            {
                Check($"character key {k} passes through when LUI declines it",
                    !T6.Content.T6ContentPlugin.ShouldConsumeEngineKey(k, luiConsumed: false));
                Check($"character key {k} is consumed when LUI takes it",
                    T6.Content.T6ContentPlugin.ShouldConsumeEngineKey(k, luiConsumed: true));
            }

            // Action slots 1..4 raise their retail word-1 bits (0x40000, 0x20000, 0x10000, 0x8000); slots 5..7 are no-ops.
            var defs = new StubDefs();
            var mpRig = new Rig { Defs = defs, RunPm = false };
            mpRig.Pm.Ps = ArmedPlayer();
            mpRig.Pm.Ps.AmmoInClip[4] = 1; // weapon 6u (carried scorestreak) has ammo
            mpRig.Pm.Ps.ActionSlotType[3] = 1;
            mpRig.Pm.Ps.ActionSlotParam[3] = 6u;
            mpRig.Builder.ResetInput(mpRig.Pm.Ps);
            (int Binding, uint ExpectedBit)[] slotCases = [(17, 0x40000u), (19, 0x20000u), (21, 0x10000u), (23, 0x8000u)];
            foreach (var (binding, bit) in slotCases)
            {
                // Advance past the 250ms ActionSlotUsageAllowed cooldown between slots.
                for (int pad = 0; pad < 5; ++pad) mpRig.Frame();
                Check($"binding {binding} handled by ClientKbuttons", !mpRig.Kb.ExecBinding(binding, '1', 1f));
                T6UserCmd slotCmd = mpRig.Frame();
                Check($"action slot binding {binding} raises word-1 bit 0x{bit:x}", (slotCmd.ButtonBits1 & bit) == bit);
            }
            // In MP (IsZombies == false), ActionSlotDown raises word-1 0x8000 without directly switching; Engine.ActionSlotSelectWeapon selects it.
            Check("MP ActionSlotDown keeps primary select before HUD ActionSlotSelectWeapon", mpRig.Builder.Weapons.WeaponSelect == 1u);
            for (int pad = 0; pad < 5; ++pad) mpRig.Frame();
            Check("MP Engine.ActionSlotSelectWeapon selects carried scorestreak weapon",
                mpRig.Builder.Weapons.ActionSlotSelectWeapon(3, mpRig.Pm.Ps, defs) && mpRig.Builder.Weapons.WeaponSelect == 6u);

            // Action slots 5..7 (+actionslot 5..7 / -actionslot 5..7) return false (retail no-op, no host fallthrough).
            for (int b = 25; b <= 30; ++b)
                Check($"actionslot 5..7 binding {b} is a silent no-op", !mpRig.Kb.ExecBinding(b, '6', 1f));

            // In Zombies (IsZombies == true), ACTIONSLOTTYPE_SPECIFYWEAPON selects directly inside CG_ActionSlotDown (cl_input.cpp:126-132).
            int zmTime = 1000;
            var zmRig = new Rig { Defs = defs, RunPm = false };
            zmRig.Builder.Weapons.Cgame = new ZombiesActionSlotCgame(() => zmTime);
            zmRig.Pm.Ps = ArmedPlayer();
            zmRig.Pm.Ps.AmmoInClip[4] = 1; // buildable/equipment weapon 6u has ammo
            zmRig.Pm.Ps.ActionSlotType[0] = 1;
            zmRig.Pm.Ps.ActionSlotParam[0] = 6u;
            zmRig.Builder.ResetInput(zmRig.Pm.Ps);
            zmRig.Kb.ExecBinding(ACTIONSLOT11, '1', 1f);
            T6UserCmd zmCmd = zmRig.Frame();
            Check("Zombies +actionslot 1 raises word-1 0x40000 and selects specify-weapon directly",
                (zmCmd.ButtonBits1 & 0x40000u) != 0 && zmCmd.WeaponData == 6u);
        }

        Console.WriteLine($"Weapon input: PASS ({checks} checks; retail-byte oracles, bindings -> latch -> builder -> shared PM).");
    }

    sealed class ZombiesActionSlotCgame(Func<int> time) : IT6WeaponSelectCgame
    {
        public int Time => time();
        public bool DemoPlaying => false;
        public uint? NextSnapOtherFlags => 4u;
        public bool InKillCam => false;
        public bool AlwaysSwitchAwayFromBriefcase => false;
        public bool UseWeaponSwitchReloadCancel => false;
        public int BriefcaseAnimType => 0;
        public bool AltModeKillstreakFix => true;
        public bool IsZombies => true;
        public bool ZombieAllowSwitchToDetonatorOnly => false;
        public int WeaponSelectTime { get; set; }
        public void SetInvalidCmdHint(int type) { }
        public void StampAmmoFadeTime() { }
        public void MenuShowNotify(int type) { }
        public void WeaponSelected(uint weapon, bool snapshotPlayerState) { }
        public void ClearToggleAds() { }
    }

    static (uint W0, uint W1) Expected(int[] kbs)
    {
        uint w0 = 0, w1 = 0;
        foreach (int kb in kbs)
            if (RetailCmdButtons.TryGetValue(kb, out var words))
            {
                w0 |= words.W0;
                w1 |= words.W1;
            }
        return (w0, w1);
    }

    static T6PlayerState ArmedPlayer()
    {
        var ps = new T6PlayerState { WeaponData = 1u };
        ps.HeldWeapons[0].Weapon = 1u;
        ps.HeldWeapons[1].Weapon = 2u;
        ps.HeldWeapons[2].Weapon = 3u;
        ps.HeldWeapons[3].Weapon = 5u; // offhand lethal (cycle skips, select traps)
        ps.HeldWeapons[4].Weapon = 6u; // carried killstreak (cycle skips, select traps)
        ps.HeldWeapons[5].Weapon = 4u; // altmode (cycle skips, select traps)
        ps.AmmoInClip[0] = 30; ps.AmmoNotInClip[0] = 90;
        ps.AmmoInClip[1] = 30; ps.AmmoNotInClip[1] = 60;
        ps.AmmoInClip[2] = 12; ps.AmmoNotInClip[2] = 24;
        return ps;
    }

    /// <summary>The key-table host the focused tests run the production latch against (the LuiCodHost's answers).</summary>
    internal sealed class Host : IClientKbuttonsHost
    {
        public bool InGame { get; set; } = true;
        public int ConnectionState { get; set; } = 10;
        public int Milliseconds { get; set; } = 5000;
        public bool LeanCountEnabled { get; set; } = true;
        public bool CommandMenuOpen { get; set; }
        public bool PreferredStanceIsStand { get; set; } = true;
        public int LastInput { get; set; }
        public Exception Trap(uint address, string what) => new T6WeaponTrap(address, what);
    }

    /// <summary>
    /// One local client as the game runs it: the key latch, the bridge, the production usercmd builder (the same Build call
    /// WalkingCharacter / T6ListenServer / T6LocalPlayerSim make) and the shared PM on a flat standing player.
    /// </summary>
    sealed class Rig
    {
        public readonly Host Host = new();
        public readonly ClientKbuttons Kb;
        public readonly T6UserCmdBuilder Builder = new();
        public readonly T6Pmove Pm;
        public IT6WeaponDefs? Defs;
        /// <summary>False: build the command only (the selection / bit-mapping checks do not need the PM).</summary>
        public bool RunPm = true;
        readonly LaneHTests.SliceHooks hooks = new();
        readonly LaneHTests.HEnv env = new();
        int time = 1000;

        public Rig()
        {
            Kb = new ClientKbuttons(Host);
            // Match the ordinary local simulation owner: weapon cycling needs an admitted cgame snapshot.
            Builder.Weapons.Cgame = new T6LocalWeaponSelectCgame(() => time);
            Pm = new T6Pmove
            {
                Ps = { ViewHeightTarget = 60, ViewHeightCurrent = 60f, GroundEntityNum = 0x3fe, CommandTime = 1000, ClientNum = 3 },
                Cmd = new T6UserCmd { ServerTime = 1050 },
                Handler = 1,
                Tracemask = 0x2818011,
            };
            T6PlayerHull.SetStanding(Pm);
        }

        /// <summary>One client frame: take the bindings' input, build the command, run the shared PM on it.</summary>
        public T6UserCmd Frame()
        {
            var (bits, weapon) = T6ClientCommandBridge.Map(Kb.TakeCommandInput());
            time += 50;
            T6UserCmd cmd = Builder.Build(new T6InputSample(0, 0, 0, 0, false, false, false, false, false, false, false, bits, weapon),
                time, false, Pm.Ps, Defs);
            if (!RunPm)
                return cmd;
            Pm.Cmd = cmd.Copy();
            T6PmoveDriver.Pmove1(Pm, hooks, env);
            return cmd;
        }
    }

    // In-memory definitions: primaries 1..3 (bullet), 4 altmode, 5 offhand lethal, 6 carried killstreak.
    internal sealed class StubDefs : IT6WeaponDefs
    {
        readonly Dictionary<uint, T6WeaponVariantDef> variants = new();

        public StubDefs()
        {
            Add(0, T6InventoryType.WEAPINVENTORY_PRIMARY, T6WeapType.WEAPTYPE_BULLET, 0);   // weapon none (index 0): the offhand slot of a player with no equipment
            Add(1, T6InventoryType.WEAPINVENTORY_PRIMARY, T6WeapType.WEAPTYPE_BULLET, 0);
            Add(2, T6InventoryType.WEAPINVENTORY_PRIMARY, T6WeapType.WEAPTYPE_BULLET, 0);
            Add(3, T6InventoryType.WEAPINVENTORY_PRIMARY, T6WeapType.WEAPTYPE_BULLET, 0);
            Add(4, T6InventoryType.WEAPINVENTORY_ALTMODE, T6WeapType.WEAPTYPE_BULLET, 0);
            Add(5, T6InventoryType.WEAPINVENTORY_OFFHAND, T6WeapType.WEAPTYPE_GRENADE, 1);
            Add(6, T6InventoryType.WEAPINVENTORY_PRIMARY, T6WeapType.WEAPTYPE_BULLET, 0, killstreak: true);
        }

        void Add(uint idx, int inv, int type, int offhand, bool killstreak = false)
        {
            // fOOPosAnimLength = 1 / ADS transition ms (100 ms in and out); aimDownSight for the bullet weapons.
            variants[idx] = new T6WeaponVariantDef
            {
                WeapDef = new T6WeaponDef
                {
                    inventoryType = inv, weapType = type, offhandSlot = offhand,
                    bIsCarriedKillstreakWeapon = killstreak, fireType = 0,
                    offhandClass = offhand != 0 ? T6OffhandClass.OFFHAND_CLASS_FRAG_GRENADE : T6OffhandClass.OFFHAND_CLASS_NONE,
                    aimDownSight = type == T6WeapType.WEAPTYPE_BULLET,
                },
                fOOPosAnimLength = [0.01f, 0.01f],
            };
        }

        public T6WeaponVariantDef? VariantOrNull(uint weaponData) =>
            variants.TryGetValue(weaponData & 0xff, out var v) ? v : null;
        public T6WeaponAttachment? AttachmentOrNull(uint weaponData, uint field) => null;
        public T6WeaponAttachment DefaultAttachment => new();
        public T6WeaponAttachmentUnique? AttachmentUniqueOrNull(uint weaponData, int index) => null;
        public int SharedAmmoCap(int index) => 0;
        public bool HasGunModel(uint weaponData, int index) => false;
        public string? XAnimName(uint weaponData, int slot) => null;
        public IT6AttachmentTable AttachmentTable => new StubTable();
        public int LastParsedWeaponIndex => 6;
        public int PlayerAnimTypeSniper => -1;
        public int PlayerAnimTypeSniperRearclip => -1;

        sealed class StubTable : IT6AttachmentTable
        {
            public int Count => 0;
            public bool IsValid(int index) => false;
            public int AttachmentIndex(int index) => 0;
            public int AttachmentPoint(int index) => 0;
            public ulong Compatible(int index) => 0;
            public string? AttachmentName(int attachment) => null;
        }
    }
}
