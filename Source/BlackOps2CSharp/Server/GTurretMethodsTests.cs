using T6.Content.Gsc;
using TI = T6.Game.GL.TurretInfo;

namespace T6.Game;

// ============================================================================
// hud suite "turret-methods" (BlackOps2CSharpTests hud <install> <map> turret-methods): the turret entity methods of
// GTurretMethods.cs against the t6mp bodies (the expected values are the bodies' stores, not the port's output).
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("turret-methods")]
    static void CheckTurretMethods(T6HudRig rig)
    {
        T6ServerGame g = rig.Game;
        rig.ConnectPlayer(0, 1);
        rig.ConnectPlayer(3, 2);
        int number = GTurretTests.SpawnTurret(rig, 100, 200, 300);
        if (number < 0)
            return;
        uint ent = T6GameMemory.Ent(number), info = g.TurretInfoOf(ent);
        var turret = new T6HudRig.EntityArg(number);
        var player = new T6HudRig.EntityArg(0);
        // The error names the entity's classname (004be5b0: "(null)" for an entity without one, as the rig's players are).
        string playerClass = g.ScriptStringForFormat(g.mem.U16(T6GameMemory.Ent(0) + GE.classname));
        string notTurret = $"error:entity type '{playerClass}' is not a turret";
        uint lerpFlags = ent + TurretLerpFlags;

        // The layout pins the bodies read: s.lerp.u.turret at entity + 0x54, its flags at +0x70, ownerNum at +0x60.
        rig.CheckEqual((int)TurretLerpFlags, 0x70, "s.lerp.u.turret.flags is entity + 0x70");
        rig.CheckEqual((int)(TurretLerp + GL.LerpEntityStateTurret.ownerNum), 0x60, "s.lerp.u.turret.ownerNum is entity + 0x60");
        rig.CheckEqual(GL.gentity_t.s + GL.entityState_s.otherEntityNum, 0xde, "s.otherEntityNum is entity + 0xde");
        rig.CheckEqual(TI.flags, 8, "TurretInfo.flags +8");
        rig.CheckEqual(TI.eTeam, 0x94, "TurretInfo.eTeam +0x94");
        rig.CheckEqual(TI.convergenceTime, 0x58, "TurretInfo.convergenceTime +0x58");
        rig.CheckEqual(TI.suppressTime, 0x60, "TurretInfo.suppressTime +0x60");
        rig.CheckEqual(TI.aiSpread, 0x8c, "TurretInfo.aiSpread +0x8c");
        rig.CheckEqual(TI.playerSpread, 0x90, "TurretInfo.playerSpread +0x90");

        // setmode (0084af90).
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1003, "a spawned turret is auto_ai");
        rig.CheckResult(rig.CallMethod(0x0084af90, turret, "manual"), "none", "setmode(manual)");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1000, "manual clears 1 | 2");
        rig.CallMethod(0x0084af90, turret, "manual_ai");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1001, "manual_ai is 1 without 2");
        rig.CallMethod(0x0084af90, turret, "auto_nonai");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1002, "auto_nonai is 2 without 1");
        rig.CallMethod(0x0084af90, turret, "auto_ai");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1003, "auto_ai sets 1 | 2");
        rig.CheckResult(rig.CallMethod(0x0084af90, turret, "bogus"), "error:Error setting the mode of a turret.\n", "setmode of an unknown mode");
        rig.CheckResult(rig.CallMethod(0x0084af90, player, "manual"), notTurret, "setmode on a player");

        // maketurretusable / maketurretunusable (0084b560 / 0084b5c0), setturretignoregoals (0084b4f0).
        rig.CallMethod(0x0084b5c0, turret);
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x0003, "maketurretunusable clears 0x1000");
        rig.CallMethod(0x0084b560, turret);
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1003, "maketurretusable sets 0x1000");
        rig.CheckResult(rig.CallMethod(0x0084b560, player), notTurret, "maketurretusable on a player");
        rig.CheckResult(rig.CallMethod(0x0084b5c0, player), notTurret, "maketurretunusable on a player");
        rig.CallMethod(0x0084b4f0, turret, 1);
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x3003, "setturretignoregoals(1) sets 0x2000");
        rig.CallMethod(0x0084b4f0, turret, 0);
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1003, "setturretignoregoals(0) clears it");

        // getturretowner (0084b050): nothing while inactive; the owner, or the none entity, while active.
        rig.CheckResult(rig.CallMethod(0x0084b050, turret), "none", "getturretowner of an inactive turret pushes nothing");
        g.mem.U8(ent + (uint)GL.gentity_t.active) = 1;
        var owner = rig.CallMethod(0x0084b050, turret);
        rig.Check(owner.Error == null && owner.Pushed == 1 && owner.Value.StartsWith("object", StringComparison.Ordinal), $"getturretowner of an active turret pushes an entity: {owner}");
        g.mem.U8(ent + (uint)GL.gentity_t.active) = 0;
        rig.CheckResult(rig.CallMethod(0x0084b050, player), notTurret, "getturretowner on a player");

        // getturretarclimits (0084b150): an array.
        var arcs = rig.CallMethod(0x0084b150, turret);
        rig.Check(arcs.Error == null && arcs.Pushed == 1 && arcs.Value.StartsWith("object", StringComparison.Ordinal), $"getturretarclimits returns an array: {arcs}");

        // The spreads (0084b2b0 / 0084b250), the times (0084b310 / 0084b420).
        rig.CallMethod(0x0084b2b0, turret, 2.5f);
        rig.CheckEqual(g.mem.F32(info + TI.playerSpread), 2.5f, "setplayerspread stores the float");
        rig.CallMethod(0x0084b250, turret, 7.25f);
        rig.CheckEqual(g.mem.F32(info + TI.aiSpread), 7.25f, "setaispread stores the float");
        rig.CallMethod(0x0084b310, turret, 1.5f);
        rig.CheckEqual(g.mem.I32(info + TI.convergenceTime + 4), 1500, "setconvergencetime(1.5) is the yaw time in ms");
        rig.CallMethod(0x0084b310, turret, 0.25f, "pitch");
        rig.CheckEqual(g.mem.I32(info + TI.convergenceTime), 250, "setconvergencetime(0.25, pitch)");
        rig.CallMethod(0x0084b310, turret, 0.75f, "yaw");
        rig.CheckEqual(g.mem.I32(info + TI.convergenceTime + 4), 750, "setconvergencetime(0.75, yaw)");
        rig.CheckResult(rig.CallMethod(0x0084b310, turret, 1.0f, "Pitch"), "error:Convergence type should be either 'pitch' or 'yaw'", "the convergence type is case sensitive");
        rig.CallMethod(0x0084b420, turret, 2.0f);
        rig.CheckEqual(g.mem.I32(info + TI.suppressTime), 2000, "setsuppressiontime(2) in ms");
        rig.CallMethod(0x0084b420, turret, 0.0625f);
        rig.CheckEqual(g.mem.I32(info + TI.suppressTime), 62, "setsuppressiontime truncates (62.5 ms)");

        // setturretteam (0085a9d0): eTeam and the low nibble of s.lerp.faction; the owner bits stay.
        uint faction = ent + GE.s_lerp + GL.LerpEntityState.faction;
        g.mem.U16(faction) = 0x35;
        rig.CheckResult(rig.CallMethod(0x0085a9d0, turret, "axis"), "none", "setturretteam(axis)");
        rig.CheckEqual(g.mem.I32(info + TI.eTeam), 2, "eTeam axis");
        rig.CheckEqual((int)g.mem.U16(faction), 0x32, "faction keeps the owner, takes the team");
        rig.CheckResult(rig.CallMethod(0x0085a9d0, turret, "bogus"),
            "error:'bogus' is an illegal team string. Must be allies, axis, team3, team4, team5, team6, team7, team8, none, or spectator.", "setturretteam of an illegal team");
        rig.CheckEqual((int)g.mem.U16(faction), 0x30, "the team nibble is cleared before the team string is read (0085aa22)");
        rig.CheckEqual(g.mem.I32(info + TI.eTeam), 2, "an illegal team leaves eTeam");

        // setturretowner (006f8470): the owner's client index above the team nibble and in u.turret.ownerNum; otherEntityNum.
        rig.CheckResult(rig.CallMethod(0x006f8470, turret, new T6HudRig.EntityArg(3)), "none", "setturretowner(player 3)");
        rig.CheckEqual((int)g.mem.U16(faction), 0x30, "faction = client 3 << 4 | the team nibble");
        rig.CallMethod(0x0085a9d0, turret, "allies");
        rig.CheckEqual((int)g.mem.U16(faction), 0x31, "setturretteam(allies) keeps the owner bits");
        rig.CheckEqual(g.mem.I32(ent + TurretLerp + GL.LerpEntityStateTurret.ownerNum), 3, "u.turret.ownerNum = 3");
        rig.CheckEqual((int)g.mem.U16(ent + GL.gentity_t.s + GL.entityState_s.otherEntityNum), 3, "otherEntityNum = the owner's number");
        rig.CallMethod(0x006f8470, turret, player);
        rig.CheckEqual((int)g.mem.U16(faction), 0x01, "faction = client 0 << 4 | team 1");
        rig.CheckResult(rig.CallMethod(0x006f8470, player, new T6HudRig.EntityArg(3)), "error:SetOwner can not be used for players or actors", "setturretowner on a player");

        // setturrettype (0046b4c0).
        g.mem.I32(lerpFlags) = 0x47;
        rig.CallMethod(0x0046b4c0, turret, "SENTRY");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x401003, "sentry sets 0x400000 (case insensitive)");
        rig.CheckEqual(g.mem.I32(lerpFlags), 0x45, "sentry: lerp flags bits 0 / 1 are 1");
        rig.CallMethod(0x0046b4c0, turret, "tow");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x041003, "tow sets 0x40000 and clears the sentry flag");
        rig.CheckEqual(g.mem.I32(lerpFlags), 0x46, "tow: lerp flags bits 0 / 1 are 2");
        rig.CallMethod(0x0046b4c0, turret, "microwave");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x021003, "microwave sets 0x20000");
        rig.CheckEqual(g.mem.I32(lerpFlags), 0xc4, "microwave: lerp flag 0x80, bits 0 / 1 clear");
        rig.CheckResult(rig.CallMethod(0x0046b4c0, turret, "cannon"), "error:cannon, Unknown turret type.", "an unknown turret type");
        rig.CheckEqual(g.mem.I32(info + TI.flags), 0x1003, "an unknown type leaves no type flag");

        // setturretcarried (008488b0), setturretminimapvisible (00848910), stopshootturret (005f4730), setturretspinning (00844ab0).
        g.mem.I32(lerpFlags) = 0;
        rig.CallMethod(0x008488b0, turret, 1);
        rig.CheckEqual(g.mem.I32(lerpFlags), 8, "setturretcarried(1) sets 8");
        rig.CallMethod(0x008488b0, turret, 0);
        rig.CheckEqual(g.mem.I32(lerpFlags), 0x20, "setturretcarried(0) clears 8 and sets 0x20");
        rig.CheckResult(rig.CallMethod(0x008488b0, player, 1), notTurret, "setturretcarried on a player");
        int eFlags = g.mem.I32(ent + GE.s_eFlags);
        rig.CallMethod(0x00848910, turret, 1);
        rig.CheckEqual(g.mem.I32(ent + GE.s_eFlags), eFlags | 0x400000, "setturretminimapvisible(1) sets eFlags 0x400000");
        rig.CallMethod(0x00848910, turret, 0);
        rig.CheckEqual(g.mem.I32(ent + GE.s_eFlags), eFlags & ~0x400000, "setturretminimapvisible(0) clears it");
        g.mem.I32(ent + GE.s_eFlags) |= 0x40;
        rig.CallMethod(0x005f4730, turret);
        rig.CheckEqual(g.mem.I32(ent + GE.s_eFlags) & 0x40, 0, "stopshootturret clears eFlags 0x40");
        uint eFlags2 = ent + GE.s_lerp + GL.LerpEntityState.eFlags2;
        rig.CallMethod(0x00844ab0, turret, 1);
        rig.CheckEqual(g.mem.U32(eFlags2) & 0x400000, 0x400000u, "setturretspinning(1) sets eFlags2 0x400000");
        rig.CallMethod(0x00844ab0, turret, 0);
        rig.CheckEqual(g.mem.U32(eFlags2) & 0x400000, 0u, "setturretspinning(0) clears it");
        rig.CheckResult(rig.CallMethod(0x00844ab0, player, 1), $"error:entity type '{playerClass}' is not a turret or vehicle", "setturretspinning on a player");

        // The arcs (00852eb0 / 00852f10 / 00852f60 / 00852fc0).
        rig.CallMethod(0x00852eb0, turret, 30.0f);
        rig.CheckEqual(g.mem.F32(info + TI.arcmin + 4), -30.0f, "setrightarc(30): arcmin[1] = -30");
        rig.CallMethod(0x00852eb0, turret, -10.0f);
        rig.CheckEqual(g.mem.F32(info + TI.arcmin + 4), 0.0f, "setrightarc(-10): never positive");
        rig.CallMethod(0x00852f10, turret, 40.0f);
        rig.CheckEqual(g.mem.F32(info + TI.arcmax + 4), 40.0f, "setleftarc(40): arcmax[1] = 40");
        rig.CallMethod(0x00852f10, turret, -5.0f);
        rig.CheckEqual(g.mem.F32(info + TI.arcmax + 4), 0.0f, "setleftarc(-5): never negative");
        rig.CallMethod(0x00852f60, turret, 20.0f);
        rig.CheckEqual(g.mem.F32(info + TI.arcmin), -20.0f, "settoparc(20): arcmin[0] = -20");
        rig.CallMethod(0x00852fc0, turret, 15.0f);
        rig.CheckEqual(g.mem.F32(info + TI.arcmax), 15.0f, "setbottomarc(15): arcmax[0] = 15");
        rig.CheckResult(rig.CallMethod(0x00852eb0, player, 1.0f), "error:entity is not a turret", "setrightarc on a player");
        rig.CheckResult(rig.CallMethod(0x00852fc0, player, 1.0f), "error:entity is not a turret", "setbottomarc on a player");

        // isfiringturret (0084f230): TurretInfo.state != 0. isturretfiring (0084dd30): eFlags 0x40, the state, or the
        // startfiring flag (TurretInfo.flags bit 4).
        rig.CheckResult(rig.CallMethod(0x0084f230, turret), "int:0", "isfiringturret of an idle turret");
        g.mem.I32(info + TI.state) = 1;
        rig.CheckResult(rig.CallMethod(0x0084f230, turret), "int:1", "isfiringturret of a busy turret");
        g.mem.I32(info + TI.state) = 0;
        rig.CheckResult(rig.CallMethod(0x0084f230, player), notTurret, "isfiringturret on a player");
        rig.CheckResult(rig.CallFn(0x0084dd30, turret), "int:0", "isturretfiring of an idle turret");
        rig.CallMethod(0x0084ae70, turret);                                                     // startfiring
        rig.CheckEqual(g.mem.I32(info + TI.flags) & 4, 4, "startfiring sets TurretInfo.flags bit 4");
        rig.CheckResult(rig.CallFn(0x0084dd30, turret), "int:1", "isturretfiring after startfiring");
        rig.CallMethod(0x0084aed0, turret);                                                     // stopfiring
        rig.CheckResult(rig.CallFn(0x0084dd30, turret), "int:0", "isturretfiring after stopfiring");
        rig.CheckResult(rig.CallFn(0x0084dd30, player), notTurret, "isturretfiring of a player");
    }
}
