using T6.Content.Gsc;
using VH = T6.Game.GL.vehicle_t;
using VP = T6.Game.GL.vehicle_physic_t;

namespace T6.Game;

// ============================================================================
// HUD suite "scorestreak-dogs-threat": verifies K9 Unit clearentitytarget
// (t6mp 00909b90) and all 5 sentient vehicle threat/sight script methods
// (vehcansee, vehseenrecently, vehclearenemy, vehsetentitytarget,
// vehclearentitytarget) plus Vehicle_UpdateSightImpl / Vehicle_UpdateThreatImpl,
// including GAME2-01 (saved target sentient decrement) and GAME2-02 (notify
// before retained vehicle pointer reload).
// ============================================================================

internal sealed partial class T6ServerGame
{
    [HudSuite("scorestreak-dogs-threat")]
    static void ScorestreakDogsThreatTests(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var g = rig.Game;
        var mem = g.mem;

        _ = g.Dvar("ai_eventDistNewEnemy") ?? g.Dvars.Dvar_RegisterFloat("ai_eventDistNewEnemy"u8, 1024f, 0f, 30000f, 0x3080, "");
        _ = g.Dvar("ai_threatUpdateInterval") ?? g.Dvars.Dvar_RegisterInt("ai_threatUpdateInterval"u8, 0, 0, 10000, 0, "");
        _ = g.Dvar("ai_foliageSeeThroughDist") ?? g.Dvars.Dvar_RegisterFloat("ai_foliageSeeThroughDist"u8, 128f, 0f, 10000f, 0, "");

        g.TestInitializeSentientPool();
        g.G_InitActors();
        g.level_time = 5000;

        // ---- 1. K9 Unit clearentitytarget (t6mp 00909b90) ----
        uint dogEnt = g.G_Spawn(), enemyEnt = g.G_Spawn(), otherEnt = g.G_Spawn();
        uint dogSentient = g.Sentient_Alloc(dogEnt);
        uint enemySentient = g.Sentient_Alloc(enemyEnt);
        uint otherSentient = g.Sentient_Alloc(otherEnt);
        uint dogActor = g.Actor_Alloc();
        mem.U32(dogActor + 4) = dogEnt;
        mem.U32(dogActor + 8) = dogSentient;
        mem.U32(dogEnt + GL.gentity_t.actor) = dogActor;
        mem.I32(dogSentient + 4) = 1;
        mem.I32(enemySentient + 4) = 2;
        mem.I32(otherSentient + 4) = 2;

        int dogEntNum = mem.I32(dogEnt + GE.s_number);
        var dogArg = new T6HudRig.EntityArg(dogEntNum);

        // 1a. Non-actor entity raises "not an actor"
        rig.CheckResult(rig.CallMethod(0x00909b90, new T6HudRig.EntityArg(mem.I32(enemyEnt + GE.s_number))),
            "error:not an actor", "clearentitytarget on non-actor fails with 'not an actor'");

        // 1b. When scriptTargetEnt == targetEnt: clears enemy, decrements attackerCount, clears scriptTargetEnt & tag
        g.EntHandle_SetEnt(dogSentient + 0x40, enemyEnt);
        mem.U16(dogSentient + 0x44) = g.scr_const["tag_origin"];
        g.Sentient_SetEnemy(dogSentient, enemyEnt, false, true);
        int attackersBefore = mem.I32(enemySentient + 0x30);
        rig.CheckResult(rig.CallMethod(0x00909b90, dogArg), "none", "clearentitytarget succeeds when scriptTargetEnt == targetEnt");
        rig.CheckEqual(mem.U16(dogSentient + 0x3c), (ushort)0, "clearentitytarget clears targetEnt when matching scriptTargetEnt");
        rig.CheckEqual(mem.U16(dogSentient + 0x40), (ushort)0, "clearentitytarget clears scriptTargetEnt");
        rig.CheckEqual(mem.U16(dogSentient + 0x44), (ushort)0, "clearentitytarget clears scriptTargetTag");
        rig.CheckEqual(mem.I32(enemySentient + 0x30), attackersBefore - 1, "clearentitytarget decrements enemy attackerCount");

        // 1c. When scriptTargetEnt != targetEnt: leaves targetEnt intact, still clears scriptTargetEnt & tag
        g.Sentient_SetEnemy(dogSentient, otherEnt, false, true);
        g.EntHandle_SetEnt(dogSentient + 0x40, enemyEnt);
        mem.U16(dogSentient + 0x44) = g.scr_const["tag_origin"];
        rig.CheckResult(rig.CallMethod(0x00909b90, dogArg), "none", "clearentitytarget succeeds when scriptTargetEnt != targetEnt");
        rig.CheckEqual(mem.U16(dogSentient + 0x3c), (ushort)(mem.I32(otherEnt + GE.s_number) + 1),
            "clearentitytarget preserves non-matching targetEnt");
        rig.CheckEqual(mem.U16(dogSentient + 0x40), (ushort)0, "clearentitytarget clears scriptTargetEnt");
        rig.CheckEqual(mem.U16(dogSentient + 0x44), (ushort)0, "clearentitytarget clears scriptTargetTag");

        // Clean up actor before vehicle tests
        g.Sentient_SetEnemy(dogSentient, 0, false, true);
        mem.U32(dogEnt + GL.gentity_t.actor) = 0;
        mem.U32(dogActor + 4) = mem.U32(dogActor + 8) = 0;
        g.Actor_ReleaseUnbound(dogActor);
        g.Sentient_Free(dogSentient);
        g.G_FreeEntity(dogEnt);

        // ---- 2. Vehicle threat & sight methods ----
        string? defName = GVehicleMethodsTests.DefOfType(g, 6, 3, 2, 0);
        rig.Check(defName != null, $"a VehicleDef is loaded for vehicle threat tests: {defName}");
        if (defName == null)
        {
            g.Sentient_Free(enemySentient);
            g.Sentient_Free(otherSentient);
            g.G_FreeEntity(enemyEnt);
            g.G_FreeEntity(otherEnt);
            return;
        }

        var (vehEnt, veh) = GVehicleMethodsTests.Vehicle(rig, 64, defName);
        var vehArg = new T6HudRig.EntityArg(64);
        var enemyArg = new T6HudRig.EntityArg(mem.I32(enemyEnt + GE.s_number));
        var otherArg = new T6HudRig.EntityArg(mem.I32(otherEnt + GE.s_number));

        // 2a. Non-sentient vehicle errors for vehsetentitytarget / vehclearentitytarget
        rig.CheckResult(rig.CallMethod(0x00869660, vehArg, enemyArg), "error:entity 64 is not a sentient\n",
            "vehsetentitytarget on non-sentient vehicle errors");
        rig.CheckResult(rig.CallMethod(0x00698110, vehArg), "error:entity 64 is not a sentient\n",
            "vehclearentitytarget on non-sentient vehicle errors");

        // Make vehicle sentient (team 1, enemies are team 2)
        mem.I32(veh + VH.team) = 1;
        rig.CheckResult(rig.CallMethod(0x00579fb0, vehArg), "none", "makesentient on test vehicle");
        uint vehSentient = mem.U32(veh + VH.sentient);
        rig.Check(vehSentient != 0, "vehicle has sentient after makesentient");

        // Position vehicle at origin facing +X, enemy in front at (200, 0, 0)
        mem.F32(vehEnt + GE.r_currentOrigin) = 0f;
        mem.F32(vehEnt + GE.r_currentOrigin + 4) = 0f;
        mem.F32(vehEnt + GE.r_currentOrigin + 8) = 0f;
        mem.F32(veh + VH.phys + VP.origin) = 0f;
        mem.F32(veh + VH.phys + VP.origin + 4) = 0f;
        mem.F32(veh + VH.phys + VP.origin + 8) = 0f;
        mem.F32(enemyEnt + GE.r_currentOrigin) = 200f;
        mem.F32(enemyEnt + GE.r_currentOrigin + 4) = 0f;
        mem.F32(enemyEnt + GE.r_currentOrigin + 8) = 0f;
        mem.I32(enemyEnt + GE.health) = 100;
        mem.I32(enemyEnt + GE.maxHealth) = 100;
        mem.F32(enemySentient + 0x24) = 8192f; // maxVisibleDist

        // 2b. vehsetentitytarget (00869660): 1 arg (default threat=1 -> immediate SetEnemy), 2 args (clamped), 3 args (tag)
        rig.CheckResult(rig.CallMethod(0x00869660, vehArg, enemyArg, 0.5f, "tag_origin"), "none",
            "vehsetentitytarget(ent, 0.5, tag_origin)");
        rig.CheckEqual(mem.U16(vehSentient + 0x40), (ushort)(mem.I32(enemyEnt + GE.s_number) + 1),
            "vehsetentitytarget sets scriptTargetEnt");
        rig.CheckEqual(mem.F32(vehSentient + 0x48), 0.5f, "vehsetentitytarget stores clamped threat 0.5");
        rig.CheckEqual(mem.U16(vehSentient + 0x44), g.scr_const["tag_origin"], "vehsetentitytarget sets scriptTargetTag");
        rig.CheckEqual(mem.U16(vehSentient + 0x3c), (ushort)0, "vehsetentitytarget with threat < 1 does not immediately set targetEnt");

        // Clamp bounds: > 1 -> 1 (and immediately sets targetEnt), < 0 -> 0
        rig.CheckResult(rig.CallMethod(0x00869660, vehArg, enemyArg, -5.0f), "none", "vehsetentitytarget clamps negative to 0");
        rig.CheckEqual(mem.F32(vehSentient + 0x48), 0.0f, "negative threat clamped to 0");

        int enemyAttackers0 = mem.I32(enemySentient + 0x30);
        rig.CheckResult(rig.CallMethod(0x00869660, vehArg, enemyArg, 2.5f), "none", "vehsetentitytarget clamps >1 to 1 and sets enemy");
        rig.CheckEqual(mem.F32(vehSentient + 0x48), 1.0f, "threat > 1 clamped to 1");
        rig.CheckEqual(mem.U16(vehSentient + 0x3c), (ushort)(mem.I32(enemyEnt + GE.s_number) + 1),
            "threat == 1 immediately sets targetEnt");
        rig.CheckEqual(mem.I32(enemySentient + 0x30), enemyAttackers0 + 1, "SetEnemy increments target attackerCount");

        // 2c. vehclearentitytarget (00698110) + GAME2-02 (clears matching enemy and then scriptTargetEnt/tag)
        rig.CheckResult(rig.CallMethod(0x00698110, vehArg), "none", "vehclearentitytarget");
        rig.CheckEqual(mem.U16(vehSentient + 0x3c), (ushort)0, "vehclearentitytarget clears matching targetEnt");
        rig.CheckEqual(mem.U16(vehSentient + 0x40), (ushort)0, "vehclearentitytarget clears scriptTargetEnt");
        rig.CheckEqual(mem.U16(vehSentient + 0x44), (ushort)0, "vehclearentitytarget clears scriptTargetTag");
        rig.CheckEqual(mem.I32(enemySentient + 0x30), enemyAttackers0, "vehclearentitytarget decrements enemy attackerCount");

        // 2d. vehclearenemy (005e85e0) + GAME2-01 (decrements saved target sentient, clears lastKnownPosTime & scriptTargetEnt)
        rig.CheckResult(rig.CallMethod(0x00869660, vehArg, enemyArg), "none", "vehsetentitytarget(ent) default threat 1");
        uint enemyInfo = g.Vehicle_SentientInfo(veh, enemySentient);
        mem.I32(enemyInfo + 0x10) = g.level_time;
        mem.U32(veh + VehSightFaceLikelyEnemyPathNode) = 0x1234;
        mem.I32(vehSentient + 0x2c) = g.level_time; // pending iEnemyNotifyTime exercises GAME2-01 broadcast path
        int attackersBeforeClear = mem.I32(enemySentient + 0x30);
        rig.CheckResult(rig.CallMethod(0x005e85e0, vehArg), "none", "vehclearenemy");
        rig.CheckEqual(mem.U16(vehSentient + 0x3c), (ushort)0, "vehclearenemy clears targetEnt");
        rig.CheckEqual(mem.U16(vehSentient + 0x40), (ushort)0, "vehclearenemy clears matching scriptTargetEnt");
        rig.CheckEqual(mem.I32(enemyInfo + 0x10), 0, "vehclearenemy zeroes enemy lastKnownPosTime");
        rig.CheckEqual(mem.U32(veh + VehSightFaceLikelyEnemyPathNode), 0u, "vehclearenemy clears faceLikelyEnemyPathNode");
        rig.CheckEqual(mem.I32(enemySentient + 0x30), attackersBeforeClear - 1, "GAME2-01: vehclearenemy decrements saved target sentient attackerCount");

        // 2e. vehcansee (00621b80) & vehseenrecently (0046c890) using visCache
        mem.U8(enemyInfo) = 1;                  // bVisible = true
        mem.I32(enemyInfo + 4) = g.level_time;  // iLastUpdateTime = now
        mem.I32(enemyInfo + 8) = g.level_time;  // iLastVisTime = now
        rig.CheckResult(rig.CallMethod(0x00621b80, vehArg, enemyArg), "int:1", "vehcansee returns cached visible=1");
        rig.CheckResult(rig.CallMethod(0x0046c890, vehArg, enemyArg, 1.0f), "int:1", "vehseenrecently returns 1 within window");
        g.level_time += 2000;
        mem.I32(enemyInfo + 4) = g.level_time;  // updated recently, but lastVis was 2000ms ago
        rig.CheckResult(rig.CallMethod(0x0046c890, vehArg, enemyArg, 1.0f), "int:0", "vehseenrecently returns 0 when lastVis expired");
        mem.U8(enemyInfo) = 0;
        rig.CheckResult(rig.CallMethod(0x00621b80, vehArg, enemyArg, 500), "int:0", "vehcansee returns cached visible=0");

        // 2f. Vehicle_UpdateSightImpl (highlyAwareRadius populates lastKnownPosTime) & Vehicle_UpdateThreatImpl (selects best enemy)
        mem.F32(otherEnt + GE.r_currentOrigin) = 1500f;
        mem.I32(otherEnt + GE.health) = 100;
        mem.I32(otherEnt + GE.maxHealth) = 100;
        uint otherInfo = g.Vehicle_SentientInfo(veh, otherSentient);
        mem.I32(otherInfo + 4) = g.level_time; // cache fresh so sight pass exercises sorting + nearby radius without player client eye
        mem.I32(enemyInfo + 0x10) = 0;
        mem.F32(veh + VehThreatHighlyAwareRadius) = 300f;
        g.Vehicle_UpdateSightImpl(veh);
        rig.CheckEqual(mem.I32(enemyInfo + 0x10), g.level_time, "Vehicle_UpdateSightImpl updates nearby enemy info via highlyAwareRadius");
        rig.CheckEqual(mem.I32(otherInfo + 0x10), 0, "Vehicle_UpdateSightImpl skips enemy outside highlyAwareRadius");

        // Give otherEnt known info farther away and enemyEnt visible closer; Vehicle_UpdateThreatImpl should select enemyEnt
        mem.I32(otherInfo + 0x10) = g.level_time;
        mem.F32(otherInfo + 0x1c) = 1500f;
        mem.U8(enemyInfo) = 1;
        mem.I32(enemyInfo + 8) = g.level_time;
        g.Vehicle_UpdateThreatImpl(veh);
        rig.CheckEqual(mem.U16(vehSentient + 0x3c), (ushort)(mem.I32(enemyEnt + GE.s_number) + 1),
            "Vehicle_UpdateThreatImpl selects closer visible enemy");
        rig.CheckEqual(mem.I32(veh + VehThreatHasThreateningEnemy), 1,
            "Vehicle_UpdateThreatImpl sets hasThreateningEnemy=1");

        // 2g. Vehicle_DissociateSentientImpl clears sentientInfo and enemy
        g.Vehicle_DissociateSentientImpl(veh, enemySentient);
        rig.CheckEqual(mem.U16(vehSentient + 0x3c), (ushort)0, "Vehicle_DissociateSentientImpl clears matching enemy");
        rig.CheckEqual(mem.I32(enemyInfo + 0x10), 0, "Vehicle_DissociateSentientImpl clears sentientInfo");

        // Cleanup
        g.Sentient_Free(vehSentient);
        g.Sentient_Free(enemySentient);
        g.Sentient_Free(otherSentient);
        g.G_FreeEntity(enemyEnt);
        g.G_FreeEntity(otherEnt);
    }
}
