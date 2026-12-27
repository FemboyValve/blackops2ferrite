using System.Reflection;
using System.Runtime.CompilerServices;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// hud suite "playerlink": GPlayerLink.cs (playerlinkto and the linked-view switches, takeplayercontrol, fakefire, finishmeleehit,
// the spectate / insertion / host settings) and Entity_GetShootAtPos, against the t6mp sequences the banners name.
// ============================================================================

internal static class GPlayerLinkTests
{
    static T6HudRig.EntityArg Ent(int n) => new(n);

    static void MakeEntity(T6ServerGame g, int n)
    {
        uint e = T6GameMemory.Ent(n);
        g.mem.U8(e + GE.r_inuse) = 1;
        g.mem.I32(e + GE.s_number) = n;
        if (n >= g.level_num_entities)
            g.level_num_entities = n + 1;
    }

    [HudSuite("playerlink")]
    static void Run(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(1, 2);
        uint client = T6GameMemory.Client(0);
        uint ent0 = T6GameMemory.Ent(0);
        MakeEntity(g, 21);
        MakeEntity(g, 22);
        MakeEntity(g, 23);
        uint e21 = T6GameMemory.Ent(21), e22 = T6GameMemory.Ent(22), e23 = T6GameMemory.Ent(23);
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(g, null);

        // ---- getshootatpos / geteye on entities ----
        g.mem.F32(e21 + GE.r_currentOrigin) = 100f; g.mem.F32(e21 + GE.r_currentOrigin + 4) = 200f; g.mem.F32(e21 + GE.r_currentOrigin + 8) = 300f;
        g.mem.F32(e21 + GE.r_mins) = 0f; g.mem.F32(e21 + GE.r_mins + 4) = 0f; g.mem.F32(e21 + GE.r_mins + 8) = 0f;
        g.mem.F32(e21 + GE.r_maxs) = 10f; g.mem.F32(e21 + GE.r_maxs + 4) = 20f; g.mem.F32(e21 + GE.r_maxs + 8) = 60f;
        rig.CheckResult(rig.CallMethod(0x00856290, Ent(21)), "vector:(105, 210, 330)", "getshootatpos: the bounds centre rotated by the angles (AnglesToAxis rows: forward, left, up), plus the origin");
        g.mem.F32(e21 + GE.r_currentAngles + 4) = 90f;
        string rotated = rig.CallMethod(0x00856290, Ent(21)).Value;
        rig.Check(rotated.StartsWith("vector:(", StringComparison.Ordinal), "getshootatpos rotated: " + rotated);
        rig.CheckResult(rig.CallMethod(0x00849710, Ent(21)), "error:getEye must be called on an AI or player, not on a '(null)'", "geteye on a non-sentient");

        // ---- take player control ----
        g.mem.I32(client + 0x104 + 72) = 5;
        rig.CheckResult(rig.CallMethod(0x006f0da0, Ent(22)), "error:entity 22 is not a script_vehicle\n", "takeplayercontrol on a non-vehicle");
        g.sl.Scr_SetString(ref g.mem.U16(e22 + GE.classname), g.scr_const["script_vehicle"]);
        rig.CheckResult(rig.CallMethod(0x006f0da0, Ent(22)), "error:entity 22 doesn't have a script_vehicle\n", "takeplayercontrol without a vehicle");
        g.mem.U32(e22 + (uint)GL.gentity_t.vehicle) = 0x1234;
        g.mem.U16(e22 + GE.r_ownerNum) = 0;
        rig.CheckResult(rig.CallMethod(0x006f0da0, Ent(22)), "none", "takeplayercontrol with no owner");
        rig.CheckEqual(g.mem.I32(client + 0x104 + 72), 5, "no owner: the rider is untouched");
        g.mem.U16(e22 + GE.r_ownerNum) = 1;
        rig.CheckResult(rig.CallMethod(0x006f0da0, Ent(22)), "none", "takeplayercontrol");
        rig.CheckEqual(g.mem.I32(client + 0x104 + 72), 0x3ff, "the owner (entity ownerNum - 1) no longer rides the vehicle");
        rig.CheckResult(rig.CallMethod(0x006f0da0, new T6HudRig.EntityArg(22, 1)), "error:not an entity", "takeplayercontrol on a non-entity");

        // ---- fake fire ----
        g.mem.I16(e21 + 0xf0) = 0;
        rig.CheckResult(rig.CallMethod(0x0084ac50, Ent(21), Ent(21), new T6HudRig.VectorArg(1, 2, 3), "defaultweapon_mp", 7),
            "error:Owner entity is not a player", "fakefire with a non-player owner");
        rig.CheckResult(rig.CallMethod(0x0084ac50, Ent(21), Ent(0), new T6HudRig.VectorArg(1, 2, 3), "no_such_weapon", 7),
            "error:Invalid weapon name no_such_weapon", "fakefire with an unknown weapon");
        rig.CheckResult(rig.CallMethod(0x0084ac50, Ent(21), Ent(0), new T6HudRig.VectorArg(1, 2, 3), "", 7),
            "error:Invalid weapon name", "fakefire with an empty weapon");
        rig.CheckResult(rig.CallMethod(0x0084ac50, Ent(21), Ent(0), new T6HudRig.VectorArg(1, 2, 3), "defaultweapon_mp", 7), "none", "fakefire on an entity");
        rig.CheckEqual(g.mem.U32(e21 + 4) & 0x40, 0x40u, "fakefire sets the fake-fire eFlag");
        rig.CheckEqual(g.mem.U8(e21 + 0xc0), (byte)0x55, "EV_FAKE_FIRE as the entity's event");
        rig.CheckEqual(g.mem.U16(e21 + 0xde), (ushort)0, "otherEntityNum = the owner's number");
        rig.CheckEqual(g.mem.U8(e21 + 0xf6), (byte)7, "un1 = parameter 3");
        g.mem.I16(ent0 + GE.s_eType) = 1;
        int before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x0084ac50, Ent(0), Ent(1), new T6HudRig.VectorArg(10.9f, -20.9f, 30), "defaultweapon_mp", 3), "none", "fakefire on a player");
        uint spawned = T6GameMemory.Ent(before);
        rig.CheckEqual(g.level_num_entities, before + 1, "fakefire on a player spawns a temp entity");
        rig.CheckEqual(g.mem.U16(spawned + GE.s_eType), (ushort)(0x55 + 0x15), "ET_EVENTS + EV_FAKE_FIRE");
        rig.CheckEqual(g.mem.F32(spawned + GE.r_currentOrigin), 10f, "the origin is truncated to whole units (x)");
        rig.CheckEqual(g.mem.F32(spawned + GE.r_currentOrigin + 4), -20f, "(y)");
        rig.CheckEqual(g.mem.U16(spawned + 0xde), (ushort)1, "otherEntityNum = owner 1");
        rig.CheckEqual(g.mem.U8(spawned + 0xf6), (byte)3, "un1 = 3");

        // ---- finishmeleehit: behind g_pmove[n].ps ----
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00825040, Ent(0), Ent(1), "defaultweapon_mp", new T6HudRig.VectorArg(1, 2, 3), new T6HudRig.VectorArg(0, 0, 1), 9, 1, 0),
            "none", "finishmeleehit before the client has run Pmove");
        rig.CheckEqual(g.level_num_entities, before, "no melee event before the first Pmove");
        T6Pmove[] pmoves = (T6Pmove[])typeof(T6ServerGame).GetField("g_pmove", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(g)!;
        pmoves[0].Gjk = (T6GjkContext)RuntimeHelpers.GetUninitializedObject(typeof(T6GjkContext));
        rig.CheckResult(rig.CallMethod(0x00825040, Ent(0), Ent(1), "defaultweapon_mp", new T6HudRig.VectorArg(1.5f, 2.5f, 3.5f), new T6HudRig.VectorArg(0, 0, 1), 9, 1, 0),
            "none", "finishmeleehit");
        spawned = T6GameMemory.Ent(before);
        rig.CheckEqual(g.level_num_entities, before + 1, "finishmeleehit spawns the melee event entity");
        rig.CheckEqual(g.mem.U16(spawned + GE.s_eType), (ushort)(0x35 + 0x15), "flag 5 selects the 0x35 event");
        rig.CheckEqual(g.mem.U16(spawned + 0xde), (ushort)0, "otherEntityNum = the victim (entity 0)");
        rig.CheckEqual(g.mem.U32(spawned + 0xd4) & 2, 2u, "eventParm bit 1 for flag 5");
        rig.CheckEqual(g.mem.F32(spawned + GE.r_currentOrigin), 1f, "melee origin truncated");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x00825040, Ent(0), Ent(1), "defaultweapon_mp", new T6HudRig.VectorArg(1, 2, 3), new T6HudRig.VectorArg(0, 0, 1), 9, 0, 0), "none", "finishmeleehit (no flags)");
        rig.CheckEqual(g.mem.U16(T6GameMemory.Ent(before) + GE.s_eType), (ushort)(0x36 + 0x15), "no flag selects the 0x36 event");
        g.mem.I32(client + 0x104 + 72) = 0x3ff;

        // ---- playerlinkto: real entity linking, then G_InitPlayerLinkAngles (t6zm 0053d890 / t6mp 005639d0) ----
        g.mem.U32(client + 0x484) = 0xf;
        g.mem.U32(client + 0x5684) = 4;
        g.mem.U32(client + 0xc) = 4;
        g.mem.U32(e21 + GE.flags) = 0x80000000;
        rig.CheckResult(rig.CallMethod(0x008439f0, Ent(0), Ent(21), "", 0.25f, 0.5f, 1.5f, -2f, 0.75f, 1), "none", "playerlinktodelta");
        rig.CheckEqual(g.mem.U32(g.mem.U32(ent0 + GL.gentity_t.tagInfo)), e21, "playerlinktodelta owns a real parent link");
        rig.CheckEqual(g.mem.U32(client + 0x484), 8u, "delta remains while entity linking clears the offset-enable bit");
        rig.CheckEqual(g.mem.U8(client + 0x56fa), (byte)1, "useTagAnglesForViewAngles = parameter 7");
        rig.CheckEqual(g.mem.U8(client + 0x56fb), (byte)0, "useBaseAnglesForViewClamp cleared");
        rig.CheckEqual(g.mem.F32(client + 0x56fc), 0.25f, "linkAnglesFrac = parameter 2");
        rig.CheckEqual(g.mem.U32(client + 0x5684) & 4, 0u, "freezecontrols released");
        rig.CheckEqual(g.mem.F32(client + 0x5714), -0.5f, "min goal 1 = -clamp(parameter 3)");
        rig.CheckEqual(g.mem.F32(client + 0x572c), 1f, "max goal 1 = clamp(parameter 4) (1.5 -> 1)");
        rig.CheckEqual(g.mem.F32(client + 0x5710), 0f, "min goal 0 = -clamp(parameter 5) (-2 -> 0; negated zero compares equal)");
        rig.CheckEqual(g.mem.F32(client + 0x5728), 0.75f, "max goal 0 = clamp(parameter 6)");
        rig.CheckEqual(g.mem.F32(client + 0x5700 + 0x08), g.mem.F32(client + 0x5710), "current min goal 0 snapped");
        rig.CheckEqual(g.mem.F32(client + 0x5700 + 0x1c), g.mem.F32(client + 0x572c), "start max goal 1 snapped");
        rig.CheckEqual(g.mem.U32(client + 0xc) & 4, 0u, "a link target that blocks mantling clears the mantle flag");
        // G_InitPlayerLinkAngles with link_useTagAnglesForViewAngles: ps.linkAngles are the parent's angles (no tag: the
        // parent's own axis, yaw 90), and the clamp (totalTime 0: fraction 1, current = goals) centres on them: range = half
        // the span, base = AngleNormalize360(max + center - range).
        Span<float> parentAxis = stackalloc float[9], parentAngles = stackalloc float[3];
        GscBuiltinsCommon.AnglesToAxis([0f, 90f, 0f], parentAxis);
        GscBuiltinsCommon.AxisToAngles(parentAxis, parentAngles);
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.linkAngles + 4), parentAngles[1], "useTagAngles: ps.linkAngles = the parent axis's angles");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.viewAngleClampRange), 0.375f, "clamp range 0 = (0.75 - 0) * 0.5");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.viewAngleClampRange + 4), 0.75f, "clamp range 1 = (1 - -0.5) * 0.5");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.viewAngleClampBase), T6GrenadeMath.AngleNormalize360(0.75f + parentAngles[0] - 0.375f), "clamp base 0");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.viewAngleClampBase + 4), T6GrenadeMath.AngleNormalize360(1f + parentAngles[1] - 0.75f), "clamp base 1 = max + center yaw - range");
        rig.CheckResult(rig.CallMethod(0x008439d0, Ent(0), Ent(21)), "none", "plain playerlinkto");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.linkAngles + 4), 0f, "without useTagAngles ps.linkAngles is zeroed");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.viewAngleClampRange + 4), 1f, "default arcs: range 1 = (1 - -1) * 0.5");
        rig.CheckEqual(g.mem.F32(client + GL.playerState_s.viewAngleClampBase + 4), T6GrenadeMath.AngleNormalize360(1f + parentAngles[1] - 1f), "the clamp still centres on the tag's yaw");
        // G_SetFixedLinkPlayer (t6zm 00428b10): no blend (fractions 1) and no delta / collision: the origin goes on the
        // parent's (the blend start fields of the player entity are zero: (t - 0) * 1 + 0), with an interpolated trajectory;
        // the first frame records the inverse link quaternion and turns the view by the identity.
        uint prevSet = client + (uint)GC.AfterSess(GL.gclient_t.prevLinkAnglesSet);
        rig.CheckEqual(g.mem.U8(prevSet), (byte)0, "a new link has no previous link angles");
        typeof(T6ServerGame).GetMethod("G_SetFixedLinkPlayer", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(g, [ent0]);
        rig.CheckEqual(g.mem.F32(ent0 + GE.r_currentOrigin), 100f, "fixed link origin x = the parent's");
        rig.CheckEqual(g.mem.F32(ent0 + GE.r_currentOrigin + 8), 300f, "fixed link origin z = the parent's");
        rig.CheckEqual(g.mem.U8(ent0 + GE.s_pos + GL.trajectory_t.trType), (byte)1, "fixed link origin trajectory is interpolated (trType 1)");
        rig.CheckEqual(g.mem.U8(prevSet), (byte)1, "the first fixed-link frame sets prevLinkAnglesSet");
        rig.CheckEqual(g.mem.U32(client + 0x484), 0u, "plain link clears delta, active and offset-enable bits");
        rig.CheckEqual(g.mem.F32(client + 0x5714), -1f, "default arcs are 1");
        rig.CheckResult(rig.CallMethod(0x008439d0, Ent(0), 5), "error:not an entity", "playerlinkto with a non-entity parameter");
        rig.CheckResult(rig.CallMethod(0x008439d0, Ent(21), Ent(22)), "error:not a player entity", "playerlinkto on a non-player");
        rig.CheckResult(rig.CallMethod(0x008439d0, new T6HudRig.EntityArg(0, 1), Ent(22)), "error:not an entity", "playerlinkto on a non-entity");

        rig.CheckResult(rig.CallMethod(0x008431e0, Ent(0)), "none", "unlink releases the real player link before testing linked-view switches");

        // ---- linked-view switches ----
        g.mem.U32(client + 0x484) = 0;
        g.mem.U32(ent0 + (uint)GL.gentity_t.tagInfo) = 0;
        rig.CheckResult(rig.CallMethod(0x008445f0, Ent(0)), "error:Player is not linked.", "playerlinkedoffsetenable when not linked");
        rig.CheckResult(rig.CallMethod(0x008446f0, Ent(0), 1), "error:Player is not linked.", "playerlinkedsetusebaseangleforviewclamp when not linked");
        g.mem.U32(ent0 + (uint)GL.gentity_t.tagInfo) = 0x77;
        rig.CheckResult(rig.CallMethod(0x008445f0, Ent(0)), "none", "playerlinkedoffsetenable");
        rig.CheckEqual(g.mem.U32(client + 0x484), 2u, "offset-enable bit");
        rig.CheckResult(rig.CallMethod(0x008446f0, Ent(0), 1), "error:Player must be linked using PlayerLinkWeaponViewToDelta()", "not linked with the weapon-view delta");
        g.mem.U32(client + 0x484) = 4;
        rig.CheckResult(rig.CallMethod(0x008446f0, Ent(0), 1), "none", "playerlinkedsetusebaseangleforviewclamp(true)");
        rig.CheckEqual(g.mem.U8(client + 0x56fb), (byte)1, "useBaseAnglesForViewClamp set");
        rig.CheckResult(rig.CallMethod(0x008446f0, Ent(0), 0), "none", "playerlinkedsetusebaseangleforviewclamp(false)");
        rig.CheckEqual(g.mem.U8(client + 0x56fb), (byte)0, "useBaseAnglesForViewClamp cleared");

        // ---- islinkedto ----
        g.mem.U32(e21 + GE.flags) = 0;
        rig.CheckResult(rig.CallMethod(0x00849420, Ent(21), Ent(22)), "int:0", "islinkedto an unlinked entity");
        g.mem.U32(e21 + GE.flags) = 0x1000;
        g.mem.U32(e21 + (uint)GL.gentity_t.tagInfo) = 0;
        rig.CheckResult(rig.CallMethod(0x00849420, Ent(21), Ent(22)), "int:0", "islinkedto without tag info");
        uint tagInfo = 0x7ff00100;
        g.mem.U32(e21 + (uint)GL.gentity_t.tagInfo) = tagInfo;
        g.mem.U32(tagInfo) = e22;
        rig.CheckResult(rig.CallMethod(0x00849420, Ent(21), Ent(22)), "int:1", "islinkedto its parent");
        rig.CheckResult(rig.CallMethod(0x00849420, Ent(21), Ent(23)), "int:0", "islinkedto another entity");
        g.mem.U32(e21 + (uint)GL.gentity_t.tagInfo) = 0;

        // ---- location selection ----
        g.SV_SetConfigstring(0x427 + 1, "arty");
        rig.CheckResult(rig.CallMethod(0x00828ca0, Ent(0), "nope"), "error:Location selector 'nope' was not precached" + (char)10, "beginlocationmortarselection with an unknown selector");
        rig.CheckResult(rig.CallMethod(0x00828ca0, Ent(0), "ARTY"), "none", "beginlocationmortarselection(ARTY)");
        rig.CheckEqual(g.mem.I32(client + 0x4b4), 3, "mortar selection type");
        rig.CheckEqual(g.mem.I32(client + 0x4b0), 0x22, "default radius 0.15 * 15 = 2 steps above selector 2 - 1... (slot 2)");
        rig.CheckResult(rig.CallMethod(0x00828ce0, Ent(0), "arty", 0.0f), "error:Radius of location selector must be greater than zero" + (char)10, "radius 0");
        g.mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapWorldSize + 4)) = 1000f;
        rig.CheckResult(rig.CallMethod(0x00828ce0, Ent(0), "arty", 500.0f), "none", "beginlocationcomlinkselection(arty, 500)");
        rig.CheckEqual(g.mem.I32(client + 0x4b4), 5, "comlink selection type");
        rig.CheckEqual(g.mem.I32(client + 0x4b0), (8 << 4) | 2, "500 / 1000 of the map = 7.5 steps, rounded up by the bias to 8");
        g.mem.F32(T6GameMemory.Level(GL.level_locals_t.compassMapWorldSize + 4)) = 0f;
        rig.CheckResult(rig.CallMethod(0x00828ce0, Ent(0), "arty", 5000.0f), "none", "radius without a map size");
        rig.CheckEqual(g.mem.I32(client + 0x4b0), (15 << 4) | 2, "5000 * 0.001 clamps to 1.0: 15 steps");
        rig.CheckResult(rig.CallMethod(0x00828ca0, Ent(0), ""), "none", "beginlocationmortarselection with the empty selector");
        rig.CheckEqual(g.mem.I32(client + 0x4b0) & 0xf, 0, "selector 0");
        rig.CheckResult(rig.CallMethod(0x00828d20, Ent(0)), "none", "endlocationselection");
        rig.CheckEqual(g.mem.I32(client + 0x4b0), 0, "location selection info cleared");
        rig.CheckResult(rig.CallMethod(0x00828d20, Ent(100)), "error:entity 100 is not a player", "endlocationselection on a non-player");
        g.SV_SetConfigstring(0x427 + 1, "");

        // ---- settings ----
        rig.CheckResult(rig.CallMethod(0x008285b0, Ent(0), "freelook", 0), "none", "allowspectateteam(freelook, false)");
        rig.CheckEqual(g.mem.U32(client + 0x54e8), 0x400u, "freelook forbidden (bit 10)");
        rig.CheckResult(rig.CallMethod(0x008285b0, Ent(0), "localplayers", 0), "none", "allowspectateteam(localplayers, false)");
        rig.CheckEqual(g.mem.U32(client + 0x54e8), 0xc00u, "localplayers forbidden (bit 11)");
        rig.CheckResult(rig.CallMethod(0x008285b0, Ent(0), "none", 0), "none", "allowspectateteam(none, false)");
        rig.CheckEqual(g.mem.U32(client + 0x54e8), 0xc01u, "none forbidden (bit 0)");
        rig.CheckResult(rig.CallMethod(0x008285b0, Ent(0), "axis", 0), "none", "allowspectateteam(axis, false)");
        rig.CheckEqual(g.mem.U32(client + 0x54e8), 0xc05u, "axis (team 2) forbidden");
        rig.CheckResult(rig.CallMethod(0x008285b0, Ent(0), "axis", 1), "none", "allowspectateteam(axis, true)");
        rig.CheckEqual(g.mem.U32(client + 0x54e8), 0xc01u, "axis allowed again");
        rig.CheckResult(rig.CallMethod(0x008285b0, Ent(0), "bogus", 1), "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.", "allowspectateteam(bogus)");
        g.mem.U32(e21 + GE.flags) = 0;
        rig.CheckResult(rig.CallMethod(0x008494e0, Ent(21), 0), "none", "allowtacticalinsertion(false)");
        rig.CheckEqual(g.mem.U32(e21 + GE.flags), 0x400u, "tactical insertion disallowed");
        rig.CheckResult(rig.CallMethod(0x008494e0, Ent(21), 1), "none", "allowtacticalinsertion(true)");
        rig.CheckEqual(g.mem.U32(e21 + GE.flags), 0u, "allowed again");
        g.mem.I32(client + 0x5b8) = 3;
        rig.CheckResult(rig.CallMethod(0x0084f3f0, Ent(0)), "int:3", "depthofplayerinwater");
        rig.CheckResult(rig.CallMethod(0x00828a30, Ent(0)), "int:0", "islocaltohost for a remote client");
        g.svs_clients[0].isLocalAddress = true;
        rig.CheckResult(rig.CallMethod(0x00828a30, Ent(0)), "int:1", "islocaltohost for the local client");
        g.svs_clients[0].isLocalAddress = false;
        rig.CheckResult(rig.CallMethod(0x004af660, Ent(0)), "int:0", "getlockonradius of the default weapon");
        rig.CheckResult(rig.CallMethod(0x008289c0, Ent(0), 1), "none", "setoffhandvisible(1)");
        rig.CheckEqual(g.mem.I32(client + 0x54f0 + 0x118), 1, "clientState.offhandWeaponVisible");
        g.mem.U32(client + 0x10) = 0;
        rig.CheckResult(rig.CallMethod(0x00829fd0, Ent(0), 0), "none", "setplacementhint(false)");
        rig.CheckEqual(g.mem.U32(client + 0x10), 0x2000000u, "weapFlags bit 25 set");
        rig.CheckResult(rig.CallMethod(0x00829fd0, Ent(0), 1), "none", "setplacementhint(true)");
        rig.CheckEqual(g.mem.U32(client + 0x10), 0u, "weapFlags bit 25 cleared");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x008500c0, Ent(1), 42), "none", "sendkillstreakdamageevent(42)");
        spawned = T6GameMemory.Ent(before);
        rig.CheckEqual(g.mem.U16(spawned + GE.s_eType), (ushort)(0x7a + 0x15), "ET_EVENTS + 0x7a");
        rig.CheckEqual(g.mem.I32(spawned + 0xd4), 42, "eventParm = 42");
        rig.CheckEqual(g.mem.U32(spawned + 0xbc), 0xfffffffdu, "visible to client 1 only");
        before = g.level_num_entities;
        rig.CheckResult(rig.CallMethod(0x008500c0, Ent(0)), "none", "sendkillstreakdamageevent()");
        rig.CheckEqual(g.mem.I32(T6GameMemory.Ent(before) + 0xd4), 0, "eventParm = 0 without a parameter");
        rig.CheckEqual(g.mem.U32(T6GameMemory.Ent(before) + 0xbc), 0xfffffffeu, "visible to client 0 only");
        rig.CheckResult(rig.CallFn(0x008540d0, Ent(0)), "string:free", "getassignedteam: no party session assigns team 0 (free)");
        rig.CheckResult(rig.CallFn(0x008540d0, new T6HudRig.EntityArg(0, 1)), "error:not an entity", "getassignedteam with a hud element");
        g.mem.Bytes(client + 0x5534, 32).Clear();
        rig.CheckResult(rig.CallMethod(0x00823fb0, Ent(0), 1), "error:Illegal call to AllowAttack(). Player '' is not a bot.", "allowattack on a human");
    }
    [HudSuite("weapon-lockon-speed")]
    static void CheckLockOnSpeed(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        T6ServerGame g = rig.Game;
        typeof(T6ServerGame).GetMethod("G_SetupWeaponDef", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(g, null);
        rig.ConnectPlayer(0, 1);
        MakeEntity(g, 21);
        uint client = T6GameMemory.Client(0);
        uint heldWeapon = g.mem.U32(client + GL.playerState_s.weapon);
        rig.CheckResult(rig.CallMethod(0x00442450, Ent(0)), "int:0", "getlockonspeed of the default weapon");
        try
        {
            foreach (string name in new[] { "smaw_mp", "usrpg_mp", "fhj18_mp", "frag_grenade_mp" })
            {
                uint weapon = g.G_GetWeaponForFullName(name);
                rig.Check(weapon != 0, "lock-on fixture resolves authored weapon " + name);
                T6WeaponDef definition = g.WeaponDefs.Def(weapon);
                // Read the independent zone image, rather than deriving the expectation from the handler's decoded field.
                int authoredSpeed = g.Database.Memory.I32(definition.Address + 0x558);
                g.mem.U32(client + GL.playerState_s.weapon) = weapon;
                rig.CheckResult(rig.CallMethod(0x00442450, Ent(0)), "int:" + authoredSpeed,
                    "getlockonspeed reads the currently held authored definition: " + name);
                g.mem.U32(client + GL.playerState_s.weapon) = weapon | 0xffffff00u;
                rig.CheckResult(rig.CallMethod(0x00442450, Ent(0)), "int:" + authoredSpeed,
                    "getlockonspeed selects only the low eight weapon-index bits: " + name);
            }
            T6WeaponDef signedDefinition = g.WeaponDefs.Def(heldWeapon);
            int savedSpeed = signedDefinition.lockOnSpeed;
            try
            {
                g.mem.U32(client + GL.playerState_s.weapon) = heldWeapon;
                signedDefinition.lockOnSpeed = int.MinValue;
                rig.CheckResult(rig.CallMethod(0x00442450, Ent(0)), "int:-2147483648",
                    "getlockonspeed preserves the definition's signed integer return");
            }
            finally
            {
                signedDefinition.lockOnSpeed = savedSpeed;
            }
        }
        finally
        {
            g.mem.U32(client + GL.playerState_s.weapon) = heldWeapon;
        }
        rig.CheckResult(rig.CallMethod(0x00442450, Ent(21)), "error:entity 21 is not a player",
            "getlockonspeed rejects a non-player entity");
        rig.CheckResult(rig.CallMethod(0x00442450, new T6HudRig.EntityArg(0, 1)), "error:not an entity",
            "getlockonspeed rejects a non-entity receiver before reading weapon memory");
    }
}
