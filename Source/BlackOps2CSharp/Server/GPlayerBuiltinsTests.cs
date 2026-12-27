using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "playerbuiltins": the player-state builtins (GPlayerBuiltins.cs, GPlayerBots.cs, GTempEntity.cs) against the t6mp
// instruction sequences they were transcribed from (Docs/T6PlayerBuiltins.md): the game-memory members they read and write, the
// values they push and the script errors they raise. Offsets are written as the disassembly reads them (client + 0x568c ...).
// ============================================================================

internal static class GPlayerBuiltinsTests
{
    static T6HudRig.EntityArg Player(int n) => new(n);

    delegate void KnockbackConsumer(uint ent, int damage, ReadOnlySpan<float> direction, int damageFlags, bool always);

    [HudSuite("player-knockback")]
    static void PlayerKnockback(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint ent = T6GameMemory.Ent(0), client = T6GameMemory.Client(0);
        byte[] originalEnt = g.mem.Bytes(ent, T6GameMemory.GENTITY_SIZE).ToArray();
        byte[] originalClient = g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
        // Arbitrary surrounding bytes expose accidental writes to unrelated entity/client fields.
        byte[] entity = Enumerable.Range(0, T6GameMemory.GENTITY_SIZE).Select(i => (byte)(i * 37 + 91)).ToArray();
        byte[] player = Enumerable.Range(0, T6GameMemory.GCLIENT_SIZE).Select(i => (byte)(i * 11 + 47)).ToArray();
        originalEnt.AsSpan((int)GE.client, 4).CopyTo(entity.AsSpan((int)GE.client, 4));
        void Restore()
        {
            entity.CopyTo(g.mem.Bytes(ent, entity.Length));
            player.CopyTo(g.mem.Bytes(client, player.Length));
        }
        void Unchanged(string reason)
        {
            rig.Check(g.mem.Bytes(ent, entity.Length).SequenceEqual(entity), reason + " preserves the whole entity");
            rig.Check(g.mem.Bytes(client, player.Length).SequenceEqual(player), reason + " preserves the whole client");
        }
        try
        {
            foreach (uint flags in new uint[] { 0, 8, 0xa5a5a5a5, 0xffffffff })
            foreach (int arg in new[] { 1, 0, 2, -1, int.MinValue, int.MaxValue })
            {
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(entity.AsSpan((int)GE.flags, 4), flags);
                Restore();
                byte[] expected = entity.ToArray();
                uint result = arg == 1 ? flags & ~8u : flags | 8u;
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan((int)GE.flags, 4), result);
                rig.CheckResult(rig.CallMethod(0x00825530, Player(0), arg), "none", $"playerknockback({arg}) returns undefined");
                rig.Check(g.mem.Bytes(ent, entity.Length).SequenceEqual(expected), $"playerknockback({arg}) changes only entity flags bit 8 from {flags:x8}");
                rig.Check(g.mem.Bytes(client, player.Length).SequenceEqual(player), "permission setter leaves velocity, timers and all client bytes alone");
            }
            Restore();
            rig.CheckResult(rig.CallMethod(0x00825530, new T6HudRig.EntityArg(0, 1)), "error:not an entity", "class validation precedes missing parameter");
            Unchanged("invalid class");
            rig.CheckResult(rig.CallMethod(0x00825530, Player(100), "wrong"), "error:entity 100 is not a player", "player validation precedes wrong parameter");
            Unchanged("non-player receiver");
            rig.Check(rig.CallMethod(0x00825530, Player(0)).Failed, "missing argument raises VM parameter error");
            Unchanged("missing argument");
            foreach (object bad in new object[] { 1f, "1", T6HudRig.Undefined.Value, new T6HudRig.VectorArg(1, 0, 0) })
            {
                rig.Check(rig.CallMethod(0x00825530, Player(0), bad).Failed, "noninteger argument raises VM type error");
                Unchanged("invalid argument");
            }

            // Call the real existing damage consumer; do not replace it with a flag-only test double.
            originalEnt.CopyTo(g.mem.Bytes(ent, originalEnt.Length));
            originalClient.CopyTo(g.mem.Bytes(client, originalClient.Length));
            var apply = typeof(T6ServerGame).GetMethod("ApplyKnockBack", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .CreateDelegate<KnockbackConsumer>(g);
            g.mem.U16(ent + GE.s_groundEntityNum) = 0x3fe;
            g.mem.U32(ent + GE.flags) = 0;
            g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
            g.mem.U32(client + GL.playerState_s.eFlags) = 0;
            g.mem.I32(client + GL.playerState_s.pm_time) = 0;
            g.mem.F32(client + GL.playerState_s.velocity) = 3f;
            g.mem.F32(client + GL.playerState_s.velocity + 4) = 4f;
            g.mem.F32(client + GL.playerState_s.velocity + 8) = 5f;
            rig.CheckResult(rig.CallMethod(0x00825530, Player(0), 2), "none", "2 disables real damage knockback");
            byte[] disabled = g.mem.Bytes(client, T6GameMemory.GCLIENT_SIZE).ToArray();
            apply(ent, 30, [1f, 0f, 0f], 0, false);
            rig.Check(g.mem.Bytes(client, disabled.Length).SequenceEqual(disabled), "disabled consumer leaves all client state unchanged");
            rig.CheckResult(rig.CallMethod(0x00825530, Player(0), 1), "none", "1 enables real damage knockback");
            apply(ent, 30, [1f, 0f, 0f], 0, false);
            float impulse = (float)(((double)T6.Content.LuiCod.Dvars.Dvar_GetFloat(g.Dvars.Dvar_FindVar("g_knockback")) * 9) * (double)0.004f);
            rig.CheckEqual(g.mem.F32(client + GL.playerState_s.velocity), 3f + impulse, "enabled real consumer adds damage impulse");
            rig.CheckEqual(g.mem.F32(client + GL.playerState_s.velocity + 4), 4f, "consumer retains perpendicular velocity");
            rig.CheckEqual(g.mem.I32(client + GL.playerState_s.pm_time), 50, "enabled real consumer starts movement timer");
            rig.CheckEqual(g.mem.U32(client + GL.playerState_s.pm_flags), 0x100u, "enabled real consumer installs pmove knockback flag");
            g.mem.I32(client + GL.playerState_s.pm_time) = 123;
            g.mem.U32(client + GL.playerState_s.pm_flags) = 0;
            apply(ent, 30, [1f, 0f, 0f], 0, false);
            rig.CheckEqual(g.mem.I32(client + GL.playerState_s.pm_time), 123, "existing movement timer is retained");
            rig.CheckEqual(g.mem.U32(client + GL.playerState_s.pm_flags), 0u, "existing timer prevents installing a new timed flag");
        }
        finally
        {
            originalEnt.CopyTo(g.mem.Bytes(ent, originalEnt.Length));
            originalClient.CopyTo(g.mem.Bytes(client, originalClient.Length));
        }
    }

    // gclient_t members by their t6mp offsets (the handlers' own immediates).
    const uint ButtonBits = 0x568c, ButtonBitsSinceLastFrame = 0x56a4, ClientFlagsOffset = 0x5684, SpectatorClient = 0x5680;
    // playerState members by t6mp offsets.
    const uint PsWeapon = 0x1b8, PmFlags = 0xc, WeapFlags = 0x10, OtherFlags = 0x18, EFlags = 0xfc, EFlags2 = 0x100, Weaponstate = 0x1d0;

    static void CheckButton(T6HudRig rig, T6ServerGame g, uint handler, uint client, uint dwordOffset, int bit, string what)
    {
        g.mem.U32(client + ButtonBits) = 0;
        g.mem.U32(client + ButtonBits + 4) = 0;
        g.mem.U32(client + ButtonBitsSinceLastFrame) = 0;
        g.mem.U32(client + ButtonBitsSinceLastFrame + 4) = 0;
        rig.CheckResult(rig.CallMethod(handler, Player(0)), "int:0", what + " with nothing pressed");
        g.mem.U32(client + ButtonBits + dwordOffset) = 1u << bit;
        rig.CheckResult(rig.CallMethod(handler, Player(0)), "int:1", what + " held");
        g.mem.U32(client + ButtonBits + dwordOffset) = 0;
        g.mem.U32(client + ButtonBitsSinceLastFrame + dwordOffset) = 1u << bit;
        rig.CheckResult(rig.CallMethod(handler, Player(0)), "int:1", what + " pressed since the last frame");
        g.mem.U32(client + ButtonBitsSinceLastFrame + dwordOffset) = ~(1u << bit);
        g.mem.U32(client + ButtonBits + dwordOffset) = ~(1u << bit);
        rig.CheckResult(rig.CallMethod(handler, Player(0)), "int:0", what + " ignores every other bit");
    }

    [HudSuite("playerbuiltins")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        using var isolate = rig.Isolate();                                                  // restores the slot flags and level.bots this suite rebinds
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        // The "human" checks need slot 0 to be a human: this suite owns the flag instead of inheriting whatever an earlier suite
        // left in the shared rig (slot 1 becomes a test client explicitly in the bots section).
        g.svs_clients[0].bIsTestClient = false;
        g.svs_clients[1].bIsTestClient = false;
        uint client = T6GameMemory.Client(0);
        uint ent = T6GameMemory.Ent(0);
        Encoding.Latin1.GetBytes("Alice").CopyTo(g.mem.Bytes(client + 0x5534, 32));

        // ---- the prologues ----
        rig.CheckResult(rig.CallMethod(0x0053c480, Player(100)), "error:entity 100 is not a player", "attackbuttonpressed on a non-client");
        rig.CheckResult(rig.CallMethod(0x0053c480, new T6HudRig.EntityArg(0, 1)), "error:not an entity", "attackbuttonpressed on a non-entity");

        // ---- buttons: dword 0 bits 31 / 29 / 21 / 17 / 16, dword 1 bits 15 / 10 ----
        CheckButton(rig, g, 0x0053c480, client, 0, 31, "attackbuttonpressed");
        CheckButton(rig, g, 0x00580800, client, 0, 29, "meleebuttonpressed");
        CheckButton(rig, g, 0x004817f0, client, 0, 21, "jumpbuttonpressed");
        CheckButton(rig, g, 0x006db910, client, 0, 17, "fragbuttonpressed");
        CheckButton(rig, g, 0x0050b310, client, 0, 16, "secondaryoffhandbuttonpressed");
        CheckButton(rig, g, 0x005f3840, client, 4, 15, "actionslotfourbuttonpressed");
        CheckButton(rig, g, 0x00665780, client, 4, 10, "inventorybuttonpressed");

        // ---- weapon state classes ----
        void CheckState(uint handler, int[] members, string what)
        {
            for (int s = 0; s <= 0x40; ++s)
            {
                g.mem.I32(client + Weaponstate) = s;
                rig.CheckResult(rig.CallMethod(handler, Player(0)), members.Contains(s) ? "int:1" : "int:0", $"{what} in weapon state {s:x}");
            }
        }
        CheckState(0x00821c10, [6, 7, 8, 0x28, 0x13, 0x14, 0x15], "isfiring");
        CheckState(0x00821cc0, [0x13, 0x14, 0x15], "ismeleeing");
        CheckState(0x00821df0, [0xb, 0xc, 0xd, 0xe, 0xf, 0x10, 0x11, 0x12], "isreloading");
        g.mem.I32(client + Weaponstate) = 0;

        // ---- flag queries ----
        g.mem.U32(client + WeapFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x004234c0, Player(0)), "int:0", "isusingoffhand with no weapon flags");
        g.mem.U32(client + WeapFlags) = 0x40000;
        rig.CheckResult(rig.CallMethod(0x004234c0, Player(0)), "int:1", "isusingoffhand with 0x40000");
        g.mem.U32(client + WeapFlags) = 2;
        rig.CheckResult(rig.CallMethod(0x004234c0, Player(0)), "int:1", "isusingoffhand with 2");
        g.mem.U32(client + WeapFlags) = ~0x40002u;
        rig.CheckResult(rig.CallMethod(0x004234c0, Player(0)), "int:0", "isusingoffhand ignores the other bits");
        g.mem.U32(client + WeapFlags) = 0;
        g.mem.U32(client + EFlags2) = 0;
        rig.CheckResult(rig.CallMethod(0x00825720, Player(0)), "int:0", "isremotecontrolling clear");
        g.mem.U32(client + EFlags2) = 0x10000000;
        rig.CheckResult(rig.CallMethod(0x00825720, Player(0)), "int:1", "isremotecontrolling with the linked-control bit");
        g.mem.U32(client + EFlags2) = 2;
        rig.CheckResult(rig.CallMethod(0x00825720, Player(0)), "int:1", "isremotecontrolling with bit 1");
        g.mem.U32(client + EFlags2) = 0;
        g.mem.U32(client + PmFlags) = 8;
        rig.CheckResult(rig.CallMethod(0x0041f4e0, Player(0)), "int:1", "isonladder");
        rig.CheckResult(rig.CallMethod(0x00633430, Player(0)), "int:0", "ismantling with the ladder flag");
        g.mem.U32(client + PmFlags) = 4;
        rig.CheckResult(rig.CallMethod(0x00633430, Player(0)), "int:1", "ismantling");
        rig.CheckResult(rig.CallMethod(0x0041f4e0, Player(0)), "int:0", "isonladder with the mantle flag");
        g.mem.U32(client + PmFlags) = 0;
        g.mem.U32(client + OtherFlags) = 0x40;
        rig.CheckResult(rig.CallMethod(0x00846ee0, Player(0)), "int:1", "isempjammed");
        g.mem.U32(client + OtherFlags) = ~0x40u;
        rig.CheckResult(rig.CallMethod(0x00846ee0, Player(0)), "int:0", "isempjammed ignores the other bits");
        g.mem.U32(client + OtherFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x00846ee0, Player(100)), "error:IsEMPJammed: Entity must be a player entity", "isempjammed on a non-player");
        rig.CheckResult(rig.CallMethod(0x00859010, Player(100)), "error:IsSprinting can only be called on a player.", "issprinting on a non-player");
        g.mem.I32(client + 0x4c0) = 0;
        g.mem.I32(client + 0x4c4) = 0;
        rig.CheckResult(rig.CallMethod(0x00859010, Player(0)), "int:0", "issprinting never sprinted");
        g.mem.I32(client + 0x4c0) = 5000;
        g.mem.I32(client + 0x4c4) = 4000;
        rig.CheckResult(rig.CallMethod(0x00859010, Player(0)), "int:1", "issprinting (start after end)");
        g.mem.I32(client + 0x4c4) = 5000;
        rig.CheckResult(rig.CallMethod(0x00859010, Player(0)), "int:0", "issprinting (start == end)");
        g.mem.I32(client + 0x4c0) = 0;
        g.mem.I32(client + 0x4c4) = 0;

        // ---- isonground: the playerState's ground entity for a client, the entity state's otherwise ----
        g.mem.U32(client + EFlags) = 0;
        g.mem.I32(client + 0xa4) = 0x3ff;
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0)), "int:0", "isonground in the air");
        g.mem.I32(client + 0xa4) = 0x3fe;
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0)), "int:1", "isonground on the world");
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0), 1), "int:1", "isonground(1) on the world");
        g.mem.I32(client + 0xa4) = 5;
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0)), "int:1", "isonground on an entity");
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0), 1), "int:0", "isonground(1) on an entity");
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0), 0), "int:1", "isonground(0) on an entity");
        g.mem.I32(client + 0xa4) = 0x3ff;
        g.mem.U32(client + EFlags) = 0x4000;
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0), 1), "int:1", "isonground in a vehicle");
        g.mem.U32(client + EFlags) = 0x100;
        rig.CheckResult(rig.CallMethod(0x00858e80, Player(0)), "int:1", "isonground on a turret");
        g.mem.U32(client + EFlags) = 0;
        uint mover = T6GameMemory.Ent(20);
        g.mem.U8(mover + GE.r_inuse) = 1;
        g.mem.U16(mover + GE.s_groundEntityNum) = 0x3ff;
        rig.CheckResult(rig.CallMethod(0x00858e80, new T6HudRig.EntityArg(20)), "int:0", "isonground for an entity in the air");
        g.mem.U16(mover + GE.s_groundEntityNum) = 7;
        rig.CheckResult(rig.CallMethod(0x00858e80, new T6HudRig.EntityArg(20)), "int:1", "isonground for an entity on another entity");
        rig.CheckResult(rig.CallMethod(0x00858e80, new T6HudRig.EntityArg(20), 1), "int:0", "isonground(1) for an entity on another entity");

        // ---- floats ----
        g.mem.F32(client + 0x1e0) = 0.75f;
        rig.CheckResult(rig.CallMethod(0x004a8ad0, Player(0)), "float:0.75", "playerads");
        g.mem.F32(client + 0x208) = 60.0f;
        rig.CheckResult(rig.CallMethod(0x00825630, Player(0)), "float:60", "getplayerviewheight");
        rig.CheckResult(rig.CallMethod(0x00848fc0, Player(0), 0.5f), "none", "setmovespeedscale");
        rig.CheckEqual(g.mem.F32(client + 0x54e0), 0.5f, "setmovespeedscale writes sess.moveSpeedScaleMultiplier");
        rig.CheckResult(rig.CallMethod(0x00848ff0, Player(0)), "float:0.5", "getmovespeedscale");
        uint other = T6GameMemory.Ent(21);
        g.mem.U8(other + GE.r_inuse) = 1;
        g.mem.I32(other + GE.s_number) = 21;
        g.mem.F32(other + GE.r_currentOrigin) = 1.4f;
        g.mem.F32(other + GE.r_currentOrigin + 4) = -2.6f;
        g.mem.F32(other + GE.r_currentOrigin + 8) = 100.0f;
        rig.CheckResult(rig.CallMethod(0x00848ff0, new T6HudRig.EntityArg(21)),
            "error:only valid on players; called on entity 21 at 1 -3 100 classname (null) targetname <undefined>\n", "getmovespeedscale on a non-player");

        // ---- sprint ----
        rig.CheckResult(rig.CallMethod(0x005dd890, Player(0), 4.0f), "none", "setsprintduration(4)");
        rig.CheckEqual(g.mem.I32(client + 0x4cc), 4000, "sprintDuration = 4000");
        rig.CheckResult(rig.CallMethod(0x004afe30, Player(0), 0.0f), "none", "setsprintcooldown(0)");
        rig.CheckEqual(g.mem.I32(client + 0x4d0), 0, "sprintCooldown = 0");
        rig.CheckResult(rig.CallMethod(0x004afe30, Player(0), 1.2345f), "none", "setsprintcooldown(1.2345)");
        rig.CheckEqual(g.mem.I32(client + 0x4d0), (int)(1.2345f * 1000.0f), "sprintCooldown truncates the float product");
        rig.CheckResult(rig.CallMethod(0x005dd890, Player(0), -1.0f), "error:setsprintduration: duration must be >= 0", "negative duration");
        rig.CheckResult(rig.CallMethod(0x005dd890, Player(0), 16383.0f), "error:setsprintduration: duration must be < 16383", "duration at the limit");
        rig.CheckResult(rig.CallMethod(0x004afe30, Player(0), -0.5f), "error:setsprintcooldown: duration must be >= 0", "negative cooldown");
        rig.CheckResult(rig.CallMethod(0x004afe30, Player(0), 99999.0f), "error:setsprintcooldown: duration must be < 16383", "cooldown over the limit");
        rig.CheckEqual(g.mem.I32(client + 0x4d0), (int)(1.2345f * 1000.0f), "a rejected cooldown leaves the member alone");

        // ---- permissions and flags ----
        rig.CheckResult(rig.CallMethod(0x00827c10, Player(0), 1), "none", "freezecontrols(true)");
        rig.CheckEqual(g.mem.U32(client + ClientFlagsOffset), 4u, "freezecontrols sets client.flags bit 2");
        rig.CheckResult(rig.CallMethod(0x00827d90, Player(0)), "none", "disableusability");
        rig.CheckEqual(g.mem.U32(client + ClientFlagsOffset), 12u, "disableusability sets bit 3");
        rig.CheckResult(rig.CallMethod(0x00827c10, Player(0), 0), "none", "freezecontrols(false)");
        rig.CheckEqual(g.mem.U32(client + ClientFlagsOffset), 8u, "freezecontrols(false) clears bit 2 only");
        rig.CheckResult(rig.CallMethod(0x00827e00, Player(0)), "none", "enableusability");
        rig.CheckEqual(g.mem.U32(client + ClientFlagsOffset), 0u, "enableusability clears bit 3");
        rig.CheckResult(rig.CallMethod(0x00827f90, Player(0)), "none", "disabledeathstreak");
        rig.CheckResult(rig.CallMethod(0x00827f90, Player(100)), "error:entity 100 is not a player", "disabledeathstreak on a non-player");
        g.mem.U32(client + PmFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x005b2120, Player(0), 0), "int:1", "allowsprint(false) answers the previous permission");
        rig.CheckEqual(g.mem.U32(client + PmFlags), 0x40000u, "allowsprint(false) sets the block flag");
        rig.CheckResult(rig.CallMethod(0x005b2120, Player(0), 1), "int:0", "allowsprint(true) answers that it was blocked");
        rig.CheckEqual(g.mem.U32(client + PmFlags), 0u, "allowsprint(true) clears the block flag");
        rig.CheckResult(rig.CallMethod(0x0061aaf0, Player(0)), "none", "gpsjammeractive");
        rig.CheckEqual(g.mem.U32(client + EFlags2), 0x1000u, "gpsjammeractive sets eFlags2 bit 12");
        rig.CheckResult(rig.CallMethod(0x006fa2b0, Player(0)), "none", "gpsjammerinactive");
        rig.CheckEqual(g.mem.U32(client + EFlags2), 0u, "gpsjammerinactive clears it");
        rig.CheckResult(rig.CallMethod(0x00826fd0, Player(0), 12345), "none", "setentertime");
        rig.CheckEqual(g.mem.I32(client + 0x54d0), 12345, "setentertime writes sess.enterTime");

        // ---- EMP ---- (the weapon-in-hand perk test reads the registered weapon definitions: G_SetupWeaponDef, as G_InitGame runs it)
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(g, null);
        g.mem.U32(client + 0x548) = 0;
        g.mem.U32(client + 0x54c) = 0;
        g.mem.U32(client + PsWeapon) = 0;
        rig.CheckResult(rig.CallMethod(0x00846e20, Player(0), 1), "none", "setempjammed(true)");
        rig.CheckEqual(g.mem.U32(client + OtherFlags), 0x40u, "setempjammed sets otherFlags bit 6");
        rig.CheckEqual(g.mem.U32(client + EFlags2), 0x80000u, "setempjammed sets eFlags2 0x80000");
        rig.CheckResult(rig.CallMethod(0x00846e20, Player(0), 0), "none", "setempjammed(false)");
        rig.CheckEqual(g.mem.U32(client + OtherFlags), 0u, "setempjammed(false) clears otherFlags");
        rig.CheckEqual(g.mem.U32(client + EFlags2), 0u, "setempjammed(false) clears eFlags2");
        g.mem.U32(client + 0x54c) = 1;
        rig.CheckResult(rig.CallMethod(0x00846e20, Player(0), 1), "none", "setempjammed(true) with the immune perk");
        rig.CheckEqual(g.mem.U32(client + OtherFlags), 0u, "the immune perk (perk 32) keeps the player unjammed");
        g.mem.U32(client + 0x54c) = 0;
        rig.CheckResult(rig.CallMethod(0x00846e20, Player(100), 1), "error:SetEMPJammed: Entity must be a player entity", "setempjammed on a non-player");

        // ---- entity flags ----
        rig.CheckResult(rig.CallMethod(0x0084bce0, new T6HudRig.EntityArg(21), 1), "none", "sethintlowpriority(true)");
        rig.CheckEqual(g.mem.U32(other + GE.flags), 0x200u, "sethintlowpriority sets gentity.flags 0x200");
        rig.CheckResult(rig.CallMethod(0x0084bce0, new T6HudRig.EntityArg(21), 0), "none", "sethintlowpriority(false)");
        rig.CheckEqual(g.mem.U32(other + GE.flags), 0u, "sethintlowpriority(false) clears it");
        rig.CheckResult(rig.CallMethod(0x0084adf0, new T6HudRig.EntityArg(21)), "none", "laseron");
        rig.CheckEqual(g.mem.U32(other + 8), 0x2000u, "laseron sets entityState.lerp.eFlags2 0x2000");
        rig.CheckResult(rig.CallMethod(0x0084ae10, new T6HudRig.EntityArg(21)), "none", "laseroff");
        rig.CheckEqual(g.mem.U32(other + 8), 0u, "laseroff clears it");
        rig.CheckResult(rig.CallMethod(0x0083cb10, new T6HudRig.EntityArg(21), 3), "error:entity 21 is not a script_vehicle" + (char)10, "setdamagestage on a non-vehicle");
        g.sl.Scr_SetString(ref g.mem.U16(other + GE.classname), g.scr_const["script_vehicle"]);
        rig.CheckResult(rig.CallMethod(0x0083cb10, new T6HudRig.EntityArg(21), 3), "error:entity 21 doesn't have a script_vehicle" + (char)10, "setdamagestage without a vehicle");
        g.mem.U32(other + (uint)GL.gentity_t.vehicle) = 0x1234;
        rig.CheckResult(rig.CallMethod(0x0083cb10, new T6HudRig.EntityArg(21), 3), "none", "setdamagestage(3)");
        rig.CheckEqual(g.mem.U8(other + 0xf6), (byte)3, "setdamagestage writes entityState byte +0xf6");
        g.mem.U32(other + (uint)GL.gentity_t.vehicle) = 0;
        g.mem.U16(other + GE.classname) = 0;
        g.mem.U32(other + 4) = 0;
        rig.CheckResult(rig.CallMethod(0x005bcc70, new T6HudRig.EntityArg(21)),
            "error:Currently only supported on entities with brush models or actors", "enableaimassist on a plain entity");
        g.mem.U8(other + 0xf9) = 1;
        rig.CheckResult(rig.CallMethod(0x005bcc70, new T6HudRig.EntityArg(21)), "none", "enableaimassist on a brush model");
        rig.CheckEqual(g.mem.U32(other + 4), 0x800u, "enableaimassist sets eFlags 0x800");
        g.mem.U8(other + 0xf9) = 0;
        rig.CheckResult(rig.CallMethod(0x0084ae70, new T6HudRig.EntityArg(21)), "error:entity type '(null)' is not a turret", "startfiring on a non-turret");

        // ---- stance ----
        g.mem.U32(client + PmFlags) = 0;
        rig.CheckResult(rig.CallMethod(0x0084b8b0, Player(0)), "string:stand", "getstance standing");
        g.mem.U32(client + PmFlags) = 1;
        rig.CheckResult(rig.CallMethod(0x0084b8b0, Player(0)), "string:prone", "getstance prone");
        g.mem.U32(client + PmFlags) = 2;
        rig.CheckResult(rig.CallMethod(0x0084b8b0, Player(0)), "string:crouch", "getstance crouch");
        g.mem.U32(client + PmFlags) = 3;
        rig.CheckResult(rig.CallMethod(0x0084b8b0, Player(0)), "string:prone", "getstance with both flags is prone");
        rig.CheckResult(rig.CallMethod(0x0084b8b0, new T6HudRig.EntityArg(21)), "error:GetStance is only defined for players.", "getstance on a non-player");
        g.mem.I16(client + 0x17c) = 0;
        g.mem.U32(client + PmFlags) = 0;
        g.mem.F32(client + 0x1fc) = 123.0f;
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(0), "prone"), "none", "setstance(prone)");
        rig.CheckEqual(g.mem.U32(client + PmFlags), 1u, "prone: flags 1");
        rig.CheckEqual(g.mem.I32(client + 0x204), 11, "prone: viewHeightTarget 11");
        rig.CheckEqual(g.mem.F32(client + 0x464), 123.0f, "prone from not-prone latches proneDirection from the yaw");
        rig.CheckEqual(g.mem.I32(client + 0x180), 0xa, "prone raises EV_PRONE as the first unpredictable event");
        rig.CheckEqual(g.mem.I16(client + 0x17c), (short)1, "the unpredictable event sequence advanced");
        g.mem.F32(client + 0x1fc) = 45.0f;
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(0), "prone"), "none", "setstance(prone) again");
        rig.CheckEqual(g.mem.F32(client + 0x464), 123.0f, "already prone keeps proneDirection");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(0), "crouch"), "none", "setstance(crouch)");
        rig.CheckEqual(g.mem.U32(client + PmFlags), 2u, "crouch: flags 2");
        rig.CheckEqual(g.mem.I32(client + 0x204), 40, "crouch: viewHeightTarget 40");
        rig.CheckEqual(g.mem.I32(client + 0x188), 9, "crouch raises EV_CROUCH (the third event: the second prone call raised one too)");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(0), "stand"), "none", "setstance(stand)");
        rig.CheckEqual(g.mem.U32(client + PmFlags), 0u, "stand: flags 0");
        rig.CheckEqual(g.mem.I32(client + 0x204), 60, "stand: viewHeightTarget = player_standingViewHeight");
        rig.CheckEqual(g.mem.I32(client + 0x18c), 8, "stand raises EV_STAND");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(0), "bogus"), "none", "setstance(bogus)");
        rig.CheckEqual(g.mem.I16(client + 0x17c), (short)4, "an unknown stance raises no event");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, new T6HudRig.EntityArg(21), "stand"), "error:SetStance is only defined for players.", "setstance on a non-player");

        // ---- angles ----
        g.mem.F32(client + 0x1f8) = 0.0f;
        g.mem.F32(client + 0x1fc) = 90.0f;
        g.mem.F32(client + 0x200) = 33.0f;
        rig.CheckResult(rig.CallMethod(0x00822850, Player(0)), "vector:(0, 90, 0)", "getplayerangles loses the roll");
        g.mem.F32(client + 0x1f8) = 30.0f;
        g.mem.F32(client + 0x1fc) = 0.0f;
        string pitched = rig.CallMethod(0x00822850, Player(0)).Value;
        rig.Check(pitched.StartsWith("vector:(30", StringComparison.Ordinal) || pitched.StartsWith("vector:(29.99", StringComparison.Ordinal), "getplayerangles pitch round trip: " + pitched);

        // ---- misc ----
        rig.CheckResult(rig.CallMethod(0x008261e0, Player(0), new T6HudRig.EntityArg(1)), "none", "setcurrentspectatorclient");
        rig.CheckEqual(g.mem.I32(client + SpectatorClient), 0, "spectatorClient from entityState.clientNum (0 for the unset test entity)");
        g.mem.U8(T6GameMemory.Ent(1) + GE.s_clientNum) = 1;
        rig.CheckResult(rig.CallMethod(0x008261e0, Player(0), new T6HudRig.EntityArg(1)), "none", "setcurrentspectatorclient(1)");
        rig.CheckEqual(g.mem.I32(client + SpectatorClient), 1, "spectatorClient = 1");
        rig.CheckResult(rig.CallMethod(0x005bfb90, Player(0), 1), "none", "needsrevive(true)");
        rig.CheckEqual(g.mem.I32(T6GameMemory.ClientInfoAddress + 0x100), 1, "bgs clientinfo[0].needsRevive");
        rig.CheckEqual(g.mem.I32(client + 0x54f0 + 0xc0), 1, "clientState.needsRevive");

        // ---- shellshock ----
        int savedLevelTime = g.level_time;
        g.level_time = 5000;
        g.SV_SetConfigstring(0x7fa + 2, "mytest");
        g.mem.U32(client + 0xc) = 0;
        g.mem.I32(client + 0x58c) = 0;
        rig.CheckResult(rig.CallMethod(0x00852680, new T6HudRig.EntityArg(21), "mytest", 1.0f),
            "error:only valid on players; called on entity 21 at 1 -3 100 classname (null) targetname <undefined>" + (char)10, "shellshock on a non-player");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "nope", 1.0f), "error:shellshock 'nope' was not precached" + (char)10, "shellshock not precached");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "MYTEST", 1.5f), "none", "shellshock(MYTEST, 1.5)");
        rig.CheckEqual(g.mem.I32(client + 0x58c), 2, "shellshockIndex is the configstring slot");
        rig.CheckEqual(g.mem.I32(client + 0x590), 5000, "shellshockTime = level.time");
        rig.CheckEqual(g.mem.I32(client + 0x594), 1500, "shellshockDuration in milliseconds");
        rig.CheckEqual(g.mem.U32(client + 0xc), 0x10000u, "a living player gets the shellshock pm_flag");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", 61.0f), "error:duration 61 should be >= 0 and <= 60", "shellshock too long");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", -1.0f), "error:duration -1 should be >= 0 and <= 60", "shellshock negative");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", 0.0f), "none", "shellshock(0)");
        rig.CheckEqual(g.mem.I32(client + 0x594), 0, "zero duration");
        g.mem.U32(client + 0x54c) = 1u << 24;
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", 2.0f), "none", "shellshock with the perk");
        rig.CheckEqual(g.mem.I32(client + 0x594), 1000, "perk_shellShockReduction (0.5) halves the duration");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", 2.0f, 0), "none", "shellshock with scaling off");
        rig.CheckEqual(g.mem.I32(client + 0x594), 2000, "the third parameter 0 skips the perk scaling");
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", 2.0f, 1), "none", "shellshock with scaling on");
        rig.CheckEqual(g.mem.I32(client + 0x594), 1000, "the third parameter 1 keeps it");
        g.mem.U32(client + 0x54c) = 0;
        g.mem.U32(client + 0xc) = 0;
        g.mem.I32(T6GameMemory.Ent(0) + GE.health) = 0;
        rig.CheckResult(rig.CallMethod(0x00852680, Player(0), "mytest", 1.0f), "none", "shellshock a dead player");
        rig.CheckEqual(g.mem.U32(client + 0xc), 0u, "a dead player gets no pm_flag");
        g.mem.I32(T6GameMemory.Ent(0) + GE.health) = 100;
        g.mem.U32(client + 0xc) = 0x10000;
        rig.CheckResult(rig.CallMethod(0x00852860, Player(0)), "none", "stopshellshock");
        rig.CheckEqual(g.mem.I32(client + 0x58c), 0, "stopshellshock clears the index");
        rig.CheckEqual(g.mem.I32(client + 0x590), 0, "and the start time");
        rig.CheckEqual(g.mem.I32(client + 0x594), 0, "and the duration");
        rig.CheckEqual(g.mem.U32(client + 0xc), 0u, "and the pm_flag");
        g.SV_SetConfigstring(0x7fa + 2, "");
        g.level_time = savedLevelTime;

        // ---- split screen ----
        g.svs_clients[0].state = 5;
        g.svs_clients[1].state = 5;
        rig.CheckResult(rig.CallMethod(0x00825330, Player(0)), "int:0", "issplitscreen for a normal client");
        g.svs_clients[0].bIsSplitscreenClient = true;
        rig.CheckResult(rig.CallMethod(0x00825330, Player(0)), "int:1", "issplitscreen for a split-screen client");
        g.svs_clients[0].state = 2;
        rig.CheckResult(rig.CallMethod(0x00825330, Player(0)), "int:0", "issplitscreen needs a connected client (state >= 3)");
        g.svs_clients[0].state = 3;
        rig.CheckResult(rig.CallMethod(0x00825330, Player(0)), "int:1", "issplitscreen from CS_CONNECTED");
        g.svs_clients[0].state = 5;
        rig.CheckResult(rig.CallMethod(0x00825330, Player(100)), "error:entity 100 is not a player", "issplitscreen on a non-player");
        rig.CheckResult(rig.CallMethod(0x008253d0, Player(0), Player(1)), "int:0", "isplayeronsamemachine: the other client is not split screen");
        g.svs_clients[1].bIsSplitscreenClient = true;
        rig.CheckResult(rig.CallMethod(0x008253d0, Player(0), Player(1)), "int:0", "isplayeronsamemachine: two remote clients are different machines");
        g.svs_clients[0].isLocalAddress = true;
        g.svs_clients[1].isLocalAddress = true;
        rig.CheckResult(rig.CallMethod(0x008253d0, Player(0), Player(1)), "int:1", "isplayeronsamemachine: two local split-screen clients");
        g.svs_clients[1].state = 4;
        rig.CheckResult(rig.CallMethod(0x008253d0, Player(0), Player(1)), "int:0", "isplayeronsamemachine needs both clients active (state 5)");
        g.svs_clients[1].state = 5;
        rig.CheckResult(rig.CallMethod(0x008253d0, Player(0), T6HudRig.Undefined.Value),
            "error:IsPlayerOnSameMachine: Player must be passed in.", "isplayeronsamemachine with an undefined parameter");
        rig.CheckResult(rig.CallMethod(0x008253d0, Player(0), Player(20)), "error:IsPlayerOnSameMachine: Player must be passed in.", "isplayeronsamemachine with a non-player entity");
        g.svs_clients[0].bIsSplitscreenClient = false;
        g.svs_clients[1].bIsSplitscreenClient = false;
        g.svs_clients[0].isLocalAddress = false;
        g.svs_clients[1].isLocalAddress = false;
        g.svs_clients[0].state = 4;
        g.svs_clients[1].state = 4;

        // ---- action slots ----
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 0, "altmode"), "error:Invalid slot (0) given, expecting 1 - 4\n", "setactionslot(0)");
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 5, "altmode"), "error:Invalid slot (5) given, expecting 1 - 4\n", "setactionslot(5)");
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 2, "altmode"), "none", "setactionslot(2, altmode)");
        rig.CheckEqual(g.mem.I32(client + 0x550 + 4), 2, "slot 2 type altmode");
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 3, "nightvision"), "none", "setactionslot(3, nightvision)");
        rig.CheckEqual(g.mem.I32(client + 0x550 + 8), 3, "slot 3 type nightvision");
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 3, ""), "none", "setactionslot(3, \"\")");
        rig.CheckEqual(g.mem.I32(client + 0x550 + 8), 0, "slot 3 cleared");
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 1, "bogus"),
            "error:Invalid option: expected \"weapon\", \"altweapon\", or \"nightvision\".\n", "setactionslot(1, bogus)");
        rig.CheckResult(rig.CallMethod(0x00828db0, Player(0), 1, "weapon", "no_such_weapon_mp"),
            "error:Unknown weapon name \"no_such_weapon_mp\".\n", "setactionslot(1, weapon, unknown)");

        // ---- face events ----
        g.mem.I16(other + 0xf0) = 0;
        rig.CheckResult(rig.CallMethod(0x00853230, new T6HudRig.EntityArg(21), "face_pain"), "none", "sendfaceevent(face_pain)");
        rig.CheckEqual(g.mem.U8(other + 0xc0), (byte)0xe2, "EV_FACE on the entity");
        rig.CheckEqual(g.mem.I32(other + 0xc4), 0xa, "face_pain is parameter 10");
        rig.CheckEqual(g.mem.I16(other + 0xf0), (short)1, "the entity event sequence advanced");
        rig.CheckResult(rig.CallMethod(0x00853230, new T6HudRig.EntityArg(21), "face_nothing"), "none", "sendfaceevent(unknown)");
        rig.CheckEqual(g.mem.I16(other + 0xf0), (short)1, "an unknown face raises nothing");

        // ---- directionalhitindicator: a temp entity only this player sees ----
        int before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00850010, Player(0), 90, 2), "none", "directionalhitindicator");
        uint temp = T6GameMemory.Ent(before);
        rig.CheckEqual(g.level_num_entities, before + 1, "directionalhitindicator spawns one entity");
        rig.CheckEqual(g.mem.U16(temp + GE.s_eType), (ushort)(0x78 + 0x15), "ET_EVENTS + 0x78");
        rig.CheckEqual(g.mem.I32(temp + 0xc4), 90, "parameter 1 (angle)");
        rig.CheckEqual(g.mem.I32(temp + 0xc8), 2, "parameter 2 (type)");
        rig.CheckEqual(g.mem.U32(temp + 0xbc), 0xfffffffeu, "visible to client 0 only");
        rig.CheckEqual(g.mem.I32(temp + GE.freeAfterEvent), 1, "freed after its event");

        // ---- bots ----
        rig.CheckResult(rig.CallMethod(0x00823e00, Player(0)), "error:Illegal call to PressAttackButton(). Player 'Alice' is not a bot.", "pressattackbutton on a human");
        rig.CheckResult(rig.CallMethod(0x00824080, Player(0)), "error:Illegal call to Melee(). Player 'Alice' is not a bot.", "pressmelee on a human");
        rig.CheckResult(rig.CallMethod(0x00823ef0, Player(0)), "error:Illegal call to PressDTPButton(). Player 'Alice' is not a bot.", "pressdtpbutton on a human");
        rig.CheckResult(rig.CallMethod(0x00824130, Player(0), 1), "error:Illegal call to AllowAds(). Player 'Alice' is not a bot.", "pressads on a human");
        rig.CheckResult(rig.CallMethod(0x00823750, Player(0), 1.0f), "error:Illegal call to PressUseButton(). Player 'Alice' is not a bot.", "pressusebutton on a human");

        rig.CheckResult(rig.CallMethod(0x00855310, Player(1)), "int:0", "istestclient for a human");
        rig.CheckResult(rig.CallMethod(0x00855310, Player(100)), "error:istestclient: entity must be a player entity", "istestclient on a non-player");

        // A test client with a record in level.bots[slot]: the buttons set bits of the record's word at +0x50c.
        // Physical slot indexing (no synthetic botIndex): slot 1 -> record base + 1*0x510.
        g.svs_clients[1].bIsTestClient = true;
        rig.CheckResult(rig.CallMethod(0x00855310, Player(1)), "int:1", "istestclient for a bot");
        g.mem.MapGlobal(0x7ff80000, 4 * 0x510, "rig level.bots");
        g.LevelU32(GL.level_locals_t.bots) = 0x7ff80000;
        uint record = 0x7ff80000 + 1 * 0x510;
        rig.CheckResult(rig.CallMethod(0x00823e00, Player(1)), "none", "pressattackbutton on a bot");
        rig.CheckEqual(g.mem.U16(record + 0x50c), (ushort)0x1000, "pressattackbutton() sets 0x1000");
        rig.CheckResult(rig.CallMethod(0x00823e00, Player(1), 2), "none", "pressattackbutton(2)");
        rig.CheckEqual(g.mem.U16(record + 0x50c), (ushort)0x5000, "pressattackbutton(2) adds 0x4000");
        rig.CheckResult(rig.CallMethod(0x00823e00, Player(1), 7), "none", "pressattackbutton(7)");
        rig.CheckEqual(g.mem.U16(record + 0x50c), (ushort)0x5000, "pressattackbutton(7) changes nothing");
        rig.CheckResult(rig.CallMethod(0x00823ef0, Player(1)), "none", "pressdtpbutton");
        rig.CheckResult(rig.CallMethod(0x00824080, Player(1)), "none", "pressmelee");
        rig.CheckResult(rig.CallMethod(0x00824130, Player(1), 1), "none", "pressads(true)");
        rig.CheckEqual(g.mem.U16(record + 0x50c), (ushort)0xd005, "buttons accumulate");
        rig.CheckResult(rig.CallMethod(0x00824130, Player(1), 0), "none", "pressads(false)");
        rig.CheckEqual(g.mem.U16(record + 0x50c), (ushort)0xd004, "pressads(false) clears bit 0");
        g.LevelI32(GL.level_locals_t.time) = 1000;
        rig.CheckResult(rig.CallMethod(0x00823750, Player(1), 0.5f), "none", "pressusebutton(0.5)");
        rig.CheckEqual(g.mem.I32(record + 0x4e4), 1500, "pressusebutton: level.time + 500");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(1), "prone"), "none", "setstance(prone) on a bot");
        rig.CheckEqual(g.mem.I32(record + 0x4e0), 2, "the bot stance record: prone is 2");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(1), "crouch"), "none", "setstance(crouch) on a bot");
        rig.CheckEqual(g.mem.I32(record + 0x4e0), 1, "crouch is 1");
        rig.CheckResult(rig.CallMethod(0x0084b7a0, Player(1), "stand"), "none", "setstance(stand) on a bot");
        rig.CheckEqual(g.mem.I32(record + 0x4e0), 0, "stand is 0");

        // bot_t.weapon (+0x4dc): G_SelectWeapon 0067d510 stores into a test client's record only (0067d54c); Bot_SetWeapon
        // 006858b0 stores unconditionally. Neighbouring records and the buttons word are untouched.
        rig.CheckEqual(g.mem.U32(record + 0x4dc), 0u, "the weapon starts at zero (no selection yet)");
        g.G_SelectWeapon(1, 0x0123);
        rig.CheckEqual(g.mem.U32(record + 0x4dc), 0x0123u, "G_SelectWeapon stores a test client's weapon");
        rig.CheckEqual(g.mem.U32(0x7ff80000 + 0x4dc), 0u, "G_SelectWeapon on a bot leaves the human slot's record alone");
        g.G_SelectWeapon(0, 0x0456);
        rig.CheckEqual(g.mem.U32(0x7ff80000 + 0x4dc), 0u, "G_SelectWeapon on a human stores nothing");
        rig.CheckEqual(g.mem.U32(record + 0x4dc), 0x0123u, "G_SelectWeapon on a human leaves the bot record alone");
        g.Bot_SetWeapon(1, 0x0789);
        rig.CheckEqual(g.mem.U32(record + 0x4dc), 0x0789u, "Bot_SetWeapon stores the weapon");
        rig.CheckEqual(g.mem.U16(record + 0x50c), (ushort)0xd004, "the weapon store leaves the button word alone");
        g.svs_clients[1].bIsTestClient = false;
    }
}
