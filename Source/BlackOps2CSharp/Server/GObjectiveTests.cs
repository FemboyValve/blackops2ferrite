using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "objective": the objective_* builtins and the per-client copy, against t6mp's behaviour (error texts from the
// disassembly, offsets of objective_t at level + 0x94, masks at level + 0x694, ps.objective at client + 0x5ec).
// ============================================================================

internal static class GObjectiveTests
{
    const uint Objectives = T6GameMemory.LevelAddress + 0x94;
    const uint Masks = T6GameMemory.LevelAddress + 0x694;

    [HudSuite("objective")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        T6GameMemory m = g.mem;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);

        // The index range check (Scr_ParamError index 0).
        rig.CheckResult(rig.CallFn(0x0084bf10, 32, "active"),
            "error:index 32 is an illegal objective index. Valid indexes are 0 to 31\n", "objective_add(32) range error");
        rig.CheckResult(rig.CallFn(0x0084c070, -1), "error:index -1 is an illegal objective index. Valid indexes are 0 to 31\n",
            "objective_delete(-1) range error");

        // objective_add: states, origin truncation.
        rig.CheckResult(rig.CallFn(0x0084bf10, 0, "active"), "none", "objective_add(0, active)");
        rig.CheckEqual(m.I32(Objectives + 0), 1, "active is state 1");
        rig.CheckResult(rig.CallFn(0x0084bf10, 1, "invisible"), "none", "objective_add(1, invisible)");
        rig.CheckEqual(m.I32(Objectives + 0x30), 2, "invisible is state 2");
        rig.CheckResult(rig.CallFn(0x0084bf10, 3, "empty"), "none", "objective_add(3, empty)");
        rig.CheckEqual(m.I32(Objectives + 3 * 0x30), 0, "empty is state 0");
        rig.CheckResult(rig.CallFn(0x0084bf10, 4, "bogus"),
            "error:Illegal objective state \"bogus\". Valid states are \"empty\", \"invisible\", \"current\", \"active\"\n",
            "objective_add(4, bogus)");
        rig.CheckResult(rig.CallFn(0x0084bf10, 2, "active", new T6HudRig.VectorArg(1.9f, -2.7f, 3.0f)), "none", "objective_add with origin");
        uint o2 = Objectives + 2 * 0x30;
        rig.CheckEqual((m.F32(o2 + 4), m.F32(o2 + 8), m.F32(o2 + 12)), (1.0f, -2.0f, 3.0f), "objective_add truncates the origin toward zero");
        rig.CheckEqual((int)m.I16(o2 + 0x10), 0x3ff, "objective_add with an origin clears the entity");

        // objective_position / onentity / clearentity.
        rig.CheckResult(rig.CallFn(0x0084c230, 2, new T6HudRig.VectorArg(5.5f, 6.5f, -7.5f)), "none", "objective_position");
        rig.CheckEqual((m.F32(o2 + 4), m.F32(o2 + 8), m.F32(o2 + 12)), (5.0f, 6.0f, -7.0f), "objective_position truncates");
        rig.CheckResult(rig.CallFn(0x0084c2c0, 2, new T6HudRig.EntityArg(0)), "none", "objective_onentity");
        rig.CheckEqual((int)m.I16(o2 + 0x10), 0, "objective_onentity stores the entity number");
        rig.CheckEqual(m.U8(T6GameMemory.Ent(0) + (uint)GE.r_svFlags) & 0x10, 0x10, "objective_onentity raises svFlags 0x10");
        rig.CheckResult(rig.CallFn(0x0084c350, 2), "none", "objective_clearentity");
        rig.CheckEqual((int)m.I16(o2 + 0x10), 0x3ff, "objective_clearentity resets entNum");
        rig.CheckEqual(m.U8(T6GameMemory.Ent(0) + (uint)GE.r_svFlags) & 0x10, 0, "objective_clearentity lowers svFlags 0x10");

        // objective_state: empty and invisible release the entity.
        rig.CallFn(0x0084c2c0, 2, new T6HudRig.EntityArg(1));
        rig.CheckResult(rig.CallFn(0x0084c120, 2, "invisible"), "none", "objective_state(invisible)");
        rig.CheckEqual((int)m.I16(o2 + 0x10), 0x3ff, "objective_state(invisible) releases the entity");
        rig.CheckResult(rig.CallFn(0x0084c120, 2, "active"), "none", "objective_state(active)");
        rig.CheckEqual(m.I32(o2), 1, "state active again");

        // Visibility masks.
        rig.CallFn(0x0084c440, 2, new T6HudRig.EntityArg(1));
        rig.CheckEqual(m.I32(Masks + 2 * 8), 2, "setinvisibletoplayer sets the player's bit");
        rig.CallFn(0x0084c3c0, 2, new T6HudRig.EntityArg(1));
        rig.CheckEqual(m.I32(Masks + 2 * 8), 0, "setvisibletoplayer clears it");
        rig.CheckResult(rig.CallFn(0x0084c3c0, 2, new T6HudRig.EntityArg(100)),
            "error:SetVisibleToPlayer called on non player entity\n", "setvisibletoplayer on a non-client entity");
        rig.CallFn(0x0084c4f0, 2);
        rig.CheckEqual((m.I32(Masks + 16), m.I32(Masks + 20)), (-1, -1), "setinvisibletoall");
        rig.CallFn(0x0084c4a0, 2);
        rig.CheckEqual((m.I32(Masks + 16), m.I32(Masks + 20)), (0, 0), "setvisibletoall");

        // Players using.
        rig.CallFn(0x0084c540, 2, new T6HudRig.EntityArg(1));
        rig.CheckEqual(m.I32(o2 + 0x28), 2, "setplayerusing sets the bit in clientUseMask");
        rig.CallFn(0x0084c5c0, 2, new T6HudRig.EntityArg(1));
        rig.CheckEqual(m.I32(o2 + 0x28), 0, "clearplayerusing clears it");
        rig.CallFn(0x0084c630, 2);
        rig.CheckEqual(m.I32(o2 + 0x28), -1, "clearallusing is -1");

        // progress (x87 product, byte).
        foreach (var (input, expected) in new[] { (0.5f, 127), (1.0f, 255), (1.5f, 255), (-1.0f, 0), (0.0f, 0), (0.004f, 1) })
        {
            rig.CallFn(0x0084c680, 2, input);
            rig.CheckEqual((int)m.U8(o2 + 0x26), expected, $"objective_setprogress({input})");
        }

        // size, flags, team, visible teams.
        rig.CallFn(0x0084c780, 2, 12.5f, 7.0f);
        rig.CheckEqual((m.F32(o2 + 0x14), m.F32(o2 + 0x18)), (12.5f, 7.0f), "objective_setsize(w, h)");
        rig.CallFn(0x0085ac10, 2, 0x1ff);
        rig.CheckResult(rig.CallFn(0x0084c730, 2), "int:255", "objective_getgamemodeflags is the low byte");
        rig.CheckResult(rig.CallFn(0x0085ac60, 2, "allies"), "none", "objective_team(allies)");
        rig.CheckEqual((int)m.U8(o2 + 0x2e), 1, "allies is team 1");
        rig.CheckResult(rig.CallFn(0x0085ac60, 2, "nonsense"),
            "error:'nonsense' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.",
            "objective_team(nonsense)");
        rig.CallFn(0x0085acb0, 2, 6);
        rig.CheckEqual((int)m.U16(o2 + 0x24), 6, "objective_visibleteams");

        // The copy into each client's playerState (client + 0x5ec + 0x30 * i): objective 2 is allies-only.
        g.G_UpdateObjectiveToClients();
        uint ps0 = T6GameMemory.Client(0) + 0x5ec + 2 * 0x30, ps1 = T6GameMemory.Client(1) + 0x5ec + 2 * 0x30;
        rig.CheckEqual(m.I32(ps0), 1, "an allies client sees the allies objective");
        rig.CheckEqual((m.F32(ps0 + 4), m.F32(ps0 + 8)), (5.0f, 6.0f), "the copy carries the origin");
        rig.CheckEqual(m.I32(ps1), 0, "an axis client does not");
        rig.CheckEqual(m.I32(T6GameMemory.Client(0) + 0x5ec), 1, "objective 0 (no team) is copied to everyone");
        rig.CheckEqual(m.I32(T6GameMemory.Client(1) + 0x5ec), 1, "objective 0 reaches the axis client");
        rig.CheckEqual(m.I32(T6GameMemory.Client(0) + 0x5ec + 3 * 0x30), 0, "an empty objective is state 0 in the copy");
        // A client's invisible bit hides objective 0 from that client only.
        rig.CallFn(0x0084c440, 0, new T6HudRig.EntityArg(1));
        g.G_UpdateObjectiveToClients();
        rig.CheckEqual(m.I32(T6GameMemory.Client(1) + 0x5ec), 0, "the invisible bit hides the objective from that client");
        rig.CheckEqual(m.I32(T6GameMemory.Client(0) + 0x5ec), 1, "and not from the other");
        g.G_UpdateObjectivesForClient(0, T6GameMemory.Client(0) + 0x800);
        rig.CheckEqual(m.I32(T6GameMemory.Client(0) + 0x800 + 0x5ec), 1, "G_UpdateObjectivesForClient fills the given ps");

        // icon.
        rig.CheckResult(rig.CallFn(0x0084c1e0, 0, "compass_waypoint"), "none", "objective_icon");
        rig.CheckEqual(m.I32(Objectives + 0x1c) != 0, true, "objective_icon stores the material index");
        rig.CheckResult(rig.CallFn(0x0084c1e0, 0, "bad\u0001icon"),
            "error:Illegal character '\u0001'(ascii 1) in objective icon name: bad\u0001icon\n", "objective_icon control character");
        rig.CheckResult(rig.CallFn(0x0084c1e0, 0, new string('x', 0x40)),
            $"error:Objective icon name is too long (> 63): {new string('x', 0x40)}\n", "objective_icon too long");

        // delete.
        rig.CallFn(0x0084c070, 2);
        rig.CheckEqual(m.I32(o2), 0, "objective_delete empties the state");
        rig.CheckEqual((int)m.I16(o2 + 0x10), 0x3ff, "objective_delete resets entNum");
        rig.CheckEqual((m.F32(o2 + 4), m.U8(o2 + 0x2e)), (0.0f, (byte)0), "objective_delete clears origin and team");
    }
}
