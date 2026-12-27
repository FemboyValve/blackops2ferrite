using T6.Content.LuiCod;

namespace T6.Game;

// The script builtins of the client field system through the rig (parameters pushed as the VM pushes them), against the
// t6mp instruction sequences (00858400 .. 00858a60) and the game-memory records the fields live in.
internal static class GClientFieldsBuiltinTests
{
    const uint RegisterClientField = 0x00858400, CodeSetClientField = 0x00858640, CodeGetClientField = 0x00858870,
        CodeSetPlayerState = 0x00858740, CodeGetPlayerState = 0x00858950, CodeSetWorld = 0x00858800,
        CodeGetWorld = 0x00858a00, GetClientFieldVersion = 0x00858a60;

    static T6HudRig.Result Expect(T6HudRig rig, Func<T6HudRig.Result> call, string expectedComError)
    {
        try
        {
            return call();
        }
        catch (T6.Content.Gsc.GscComErrorException e)
        {
            rig.CheckEqual(e.Text, expectedComError, "Com_Error text");
            return new T6HudRig.Result("", e.Text, 0);
        }
    }

    public static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        g.BG_InitClientFields();
        rig.ConnectPlayer(0, 1);
        // Entities: 20 = a script mover (eType 6), 21 = a free slot (eType 0), 22 = a corpse (eType 2: no field set).
        foreach ((int n, short eType) in new (int, short)[] { (20, 6), (21, 0), (22, 2) })
        {
            uint ent = T6GameMemory.Ent(n);
            g.mem.U8(ent + GE.r_inuse) = 1;
            g.mem.I32(ent + GE.s_number) = n;
            g.mem.I16(ent + GE.s_eType) = eType;
        }

        // ---- registration errors ----
        rig.CheckResult(rig.CallFn(RegisterClientField, "bogus", "x", 1, 4, "int"), "error:bogus not a valid name for a clientfield set.", "unknown set");
        rig.CheckResult(rig.CallFn(RegisterClientField, "world", "x", 1, 33, "int"), "error:RegisterClientField can only accept bit ranges between 1 and 32.  33 requested.", "33 bits");
        rig.CheckResult(rig.CallFn(RegisterClientField, "world", "x", 1, 0, "int"), "error:RegisterClientField can only accept bit ranges between 1 and 32.  0 requested.", "0 bits");
        Expect(rig, () => rig.CallFn(RegisterClientField, "world", "x", 1, 4, "double"), "Unknown type passed to BG_GetClientFieldTypeFromTypeName");
        // The 5-parameter minimum / 7 maximum are the builtin table's (GscBuiltins.g.cs: 5, 7), enforced by the VM.

        // ---- registrations ----
        rig.CheckResult(rig.CallFn(RegisterClientField, "world", "alpha", 1, 4, "int"), "none", "register alpha");
        rig.CheckResult(rig.CallFn(RegisterClientField, "World", "beta", 3, 5, "int"), "none", "register beta (set name case-insensitive)");
        rig.CheckResult(rig.CallFn(RegisterClientField, "world", "ratio", 1, 9, "float", 0.0f, 100.0f), "none", "register ratio");
        rig.CheckResult(rig.CallFn(RegisterClientField, "world", "unitratio", 1, 8, "float"), "none", "register unitratio (defaults 0, 1)");
        rig.CheckResult(rig.CallFn(RegisterClientField, "scriptmover", "state", 1, 3, "int"), "none", "register scriptmover state");
        rig.CheckResult(rig.CallFn(RegisterClientField, "toplayer", "ammo", 1, 12, "int"), "none", "register toplayer ammo");
        rig.CheckResult(rig.CallFn(RegisterClientField, "toplayer", "stamina", 1, 10, "float", -1.0f, 1.0f), "none", "register toplayer stamina");
        rig.CheckResult(rig.CallFn(GetClientFieldVersion, "world", "beta"), "int:3", "version of beta");
        rig.CheckResult(rig.CallFn(GetClientFieldVersion, "world", "missing"), "int:0", "version of an unknown field");
        rig.CheckResult(rig.CallFn(GetClientFieldVersion, "bogus", "beta"), "int:0", "version in an unknown set");
        Expect(rig, () => rig.CallFn(RegisterClientField, "world", "alpha", 1, 4, "int"), "Attempt to register ClientField alpha failed.  Client Field set 'world' either already contains a field called alpha, or a hash collision has occurred.");

        g.BG_FinalizeClientFieldRegistration();
        Expect(rig, () => { g.BG_FinalizeClientFieldRegistration(); return new T6HudRig.Result("", null, 0); },
            "Re-finalization of clientfield registration not allowed.");
        Expect(rig, () => rig.CallFn(RegisterClientField, "world", "late", 1, 4, "int"),
            "Attempt to register Client Field late post finalization of Client Field registration period failed.");

        // ---- world fields: level.matchState.archivedState.worldFields[0] (match state + 0x14) ----
        uint world = T6GameMemory.Level(GL.level_locals_t.matchState) + 0x14;
        rig.CheckResult(rig.CallFn(CodeSetWorld, "alpha", 9), "none", "set world alpha");
        rig.CheckResult(rig.CallFn(CodeSetWorld, "beta", 21), "none", "set world beta");
        rig.CheckEqual(g.mem.U32(world), 21u << 4 | 9u, "world word 0 = beta << 4 | alpha");
        rig.CheckResult(rig.CallFn(CodeGetWorld, "alpha"), "int:9", "get world alpha");
        rig.CheckResult(rig.CallFn(CodeGetWorld, "beta"), "int:21", "get world beta");
        rig.CheckResult(rig.CallFn(CodeSetWorld, "alpha", 99), "none", "set world alpha past its range");
        rig.CheckEqual(g.mem.U32(world) & 0xf, 0u, "alpha 99 clamps to 1 << 4 = 16, whose low four bits are 0 (retail clamps to 2^bits)");
        rig.CheckResult(rig.CallFn(CodeSetWorld, "ratio", 50.0f), "none", "set world ratio");
        rig.CheckEqual(g.mem.U32(world) >> 9 & 0x1ff, 256u, "ratio 50 of 0..100 in 9 bits = 256");
        rig.CheckResult(rig.CallFn(CodeGetWorld, "ratio"), "float:" + ((float)(0.0 + 100.0 / 511 * 256)).ToString("R", System.Globalization.CultureInfo.InvariantCulture), "get world ratio");
        try
        {
            rig.CallFn(CodeSetWorld, "nofield", 1);
            rig.Check(false, "an unregistered world field is retail's NULL dereference: a loud trap");
        }
        catch (T6GameTrap e)
        {
            rig.CheckEqual(e.Address, 0x00858800u, "unregistered world field traps at the builtin");
        }

        // ---- entities ----
        T6HudRig.EntityArg mover = new(20), freeSlot = new(21), corpse = new(22), nonEntity = new(0, 1);
        rig.CheckResult(rig.CallFn(CodeSetClientField, mover, "state", 5), "none", "set scriptmover state");
        rig.CheckEqual(g.mem.U32(T6GameMemory.Ent(20) + 4 + 0x78) & 7, 5u, "the mover's lerp word (entity + 4 + 0x78)");
        rig.CheckResult(rig.CallFn(CodeGetClientField, mover, "state"), "int:5", "get scriptmover state");
        rig.CheckResult(rig.CallFn(CodeGetClientField, freeSlot, "state"), "int:0", "eType 0 answers 0");
        rig.CheckResult(rig.CallFn(CodeSetClientField, freeSlot, "state", 5), "none", "eType 0 set does nothing");
        rig.CheckResult(rig.CallFn(CodeSetClientField, corpse, "state", 5), "error:Unknown client field set.", "no field set for a corpse");
        rig.CheckResult(rig.CallFn(CodeGetClientField, corpse, "state"), "error:Unknown client field set.", "get: no field set for a corpse");
        rig.CheckResult(rig.CallFn(CodeSetClientField, mover, "nofield", 1), "error:Client field does not exist.", "unregistered entity field");
        rig.CheckResult(rig.CallFn(CodeSetClientField, nonEntity, "state", 1), "error:not an entity", "a hudelem is not an entity");

        // ---- player state: gclient_t + 0x4fc (toplayer word 0), the player entity's set is "allplayers" (4: no field registered) ----
        T6HudRig.EntityArg player = new(0);
        uint client = T6GameMemory.Client(0);
        rig.CheckResult(rig.CallFn(CodeSetPlayerState, player, "ammo", 300), "none", "set toplayer ammo");
        rig.CheckEqual(g.mem.U32(client + (uint)GL.playerState_s.clientFields) & 0xfff, 300u, "playerState.clientFields");
        rig.CheckResult(rig.CallFn(CodeGetPlayerState, player, "ammo"), "int:300", "get toplayer ammo");
        rig.CheckResult(rig.CallFn(CodeSetPlayerState, player, "stamina", 0.5f), "none", "set toplayer stamina");
        rig.CheckResult(rig.CallFn(CodeSetPlayerState, mover, "ammo", 1), "error:GScr_CodeSetPlayerStateClientField: must be called on a player.", "ps set on a non-player");
        rig.CheckResult(rig.CallFn(CodeGetPlayerState, mover, "ammo"), "error:GScr_CodeGetPlayerStateClientField: must be called on a player.", "ps get on a non-player");
        rig.CheckResult(rig.CallFn(CodeSetClientField, player, "x", 1), "error:Client field does not exist.", "allplayers field is not registered");
    }
}
