using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "plane-spawn" (BlackOps2CSharpTests hud <install> <map> plane-spawn): spawnplane (GPlane.cs) against the
// t6mp body 0085a890.
// ============================================================================

internal static class GPlaneTests
{
    [HudSuite("plane-spawn")]
    static void Spawn(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(3, 2);
        rig.CheckEqual(GC.sess_cs + GL.clientState_s.team, 0x54f4, "sess.cs.team is client + 0x54f4 (t6mp 0085a942)");

        // A script_model plane: InitScriptMover stores eType 6 over spawnplane's 0xd (t6mp 005f06b7); the owner's team and
        // client index stay in s.lerp.faction.
        var plane = rig.CallFn(0x0085a890, new T6HudRig.EntityArg(3), "script_model", new T6HudRig.VectorArg(100, 200, 3000));
        rig.Check(plane.Error == null && plane.Pushed == 1 && plane.Value.StartsWith("object", StringComparison.Ordinal), $"spawnplane returns the entity: {plane}");
        int number = FindEntity(g, 100, 200, 3000);
        rig.Check(number >= 0, "the plane entity is in use at the origin");
        if (number >= 0)
        {
            uint ent = T6GameMemory.Ent(number);
            rig.CheckEqual((int)g.mem.I16(ent + GE.s_eType), 6, "a script_model plane is a script mover (eType 6)");
            rig.CheckEqual((int)g.mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction), (3 << 4) | 2, "faction = owner client << 4 | owner team");
            rig.CheckEqual((int)g.mem.U8(ent + GE.handler), 9, "handler 9 (script_model)");
            rig.CheckEqual(g.mem.I32(ent + GE.spawnflags), 0, "no spawnflags parameter is 0");
        }

        // spawnflags: parameter 3.
        rig.CallFn(0x0085a890, new T6HudRig.EntityArg(0), "script_origin", new T6HudRig.VectorArg(-50, 60, 70), 5);
        number = FindEntity(g, -50, 60, 70);
        rig.Check(number >= 0, "the script_origin plane is in use");
        if (number >= 0)
        {
            uint ent = T6GameMemory.Ent(number);
            rig.CheckEqual(g.mem.I32(ent + GE.spawnflags), 5, "spawnflags from parameter 3");
            rig.CheckEqual((int)g.mem.U16(ent + GE.s_lerp + GL.LerpEntityState.faction), (0 << 4) | 1, "faction of owner 0, team 1");
        }

        // The owner must be a player; a class with no dynamic spawn function is the script error.
        rig.Check(rig.CallFn(0x0085a890, new T6HudRig.EntityArg(number), "script_model", new T6HudRig.VectorArg(0, 0, 0)).Error?.Contains("Owner entity is not a player", StringComparison.Ordinal) == true,
            "a non-player owner is the parameter error");
        rig.CheckResult(rig.CallFn(0x0085a890, new T6HudRig.EntityArg(0), "no_such_class", new T6HudRig.VectorArg(0, 0, 0)),
            "error:unable to spawn \"no_such_class\" entity", "an unknown class");
    }

    static int FindEntity(T6ServerGame g, float x, float y, float z)
    {
        for (int i = 18; i < T6GameMemory.MAX_GENTITIES; ++i)
        {
            uint ent = T6GameMemory.Ent(i);
            if (g.mem.U8(ent + GE.r_inuse) != 0 && g.mem.F32(ent + GE.r_currentOrigin) == x && g.mem.F32(ent + GE.r_currentOrigin + 4) == y
                && g.mem.F32(ent + GE.r_currentOrigin + 8) == z)
                return i;
        }
        return -1;
    }
}
