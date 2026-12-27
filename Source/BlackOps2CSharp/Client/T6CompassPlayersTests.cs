using System.Numerics;
using T6.Content.LuiCod;

namespace T6.Game;

internal static class T6CompassPlayersTests
{
    [HudSuite("compass-players-client")]
    static void CompassPlayersClient(T6HudRig rig)
    {
        var engine = rig.ClientEngine;
        using var scope = engine.Enter();
        var savedCg = engine.cgArray;
        var savedOverride = LuiCod.WeaponPerksOverride;
        try
        {
            LuiCod.WeaponPerksOverride = (_, _) => { };
            var cg = engine.cgArray = new LuiCodCgame { time = 5000, drawHud = 1, clientNum = 0 };
            cg.nextSnap = new LuiCodSnapshot { serverTime = 5000 };
            cg.nextSnap.ps.clientNum = 0;
            cg.compassNorth[0] = 0.0f;
            cg.compassNorth[1] = 1.0f;
            cg.compassMapUpperLeft[0] = -1000.0f;
            cg.compassMapUpperLeft[1] = 1000.0f;
            cg.compassMapWorldSize[0] = 2000.0f;
            cg.compassMapWorldSize[1] = 2000.0f;

            // Local client 0 on team 1, friendly 1 on team 1, enemy 2 on team 2.
            cg.clientinfo[0].infoValid = true; cg.clientinfo[0].team = 1;
            cg.clientinfo[1].infoValid = true; cg.clientinfo[1].team = 1;
            cg.clientinfo[2].infoValid = true; cg.clientinfo[2].team = 2;

            cg.clientEntities[1].flags378 = 2;
            cg.clientEntities[1].nextStateType = 1;
            cg.clientEntities[1].poseOrigin = new Vector3(120.0f, -80.0f, 0.0f);
            cg.clientEntities[1].poseOriginValid = true;
            cg.clientEntities[1].poseYaw = 45.0f;

            cg.clientEntities[2].flags378 = 2;
            cg.clientEntities[2].nextStateType = 1;
            cg.clientEntities[2].poseOrigin = new Vector3(-200.0f, 300.0f, 0.0f);
            cg.clientEntities[2].poseOriginValid = true;
            cg.clientEntities[2].poseYaw = 180.0f;
            cg.clientEntities[2].nextStateLerpEFlags2 = 0x1000u; // GPS jammer active

            // 1. CG_CompassUpdatePlayers populates friendly and enemy entries.
            LuiCod.CG_CompassUpdatePlayers(0, cg);

            var friendly = cg.compassActors[1];
            rig.CheckEqual(friendly.lastUpdate, 5000, "friendly lastUpdate set to cg.time");
            rig.CheckEqual(friendly.lastPos[0], 120.0f, "friendly lastPos.x");
            rig.CheckEqual(friendly.lastPos[1], -80.0f, "friendly lastPos.y");
            rig.CheckEqual(friendly.lastYaw, 45.0f, "friendly lastYaw");
            rig.CheckEqual(friendly.flags & 8, 0, "friendly is not marked enemy");

            var enemy = cg.compassActors[2];
            rig.CheckEqual(enemy.lastUpdate, 5000, "enemy lastUpdate set to cg.time");
            rig.CheckEqual(enemy.lastPos[0], -200.0f, "enemy lastPos.x");
            rig.CheckEqual(enemy.lastPos[1], 300.0f, "enemy lastPos.y");
            rig.CheckEqual(enemy.lastYaw, 180.0f, "enemy lastYaw");
            rig.CheckEqual(enemy.flags & 8, 8, "enemy is marked enemy");
            rig.CheckEqual(enemy.flags & 2, 2, "enemy gpsJammerActive copied from eFlags2 0x1000");

            // 2. Unsuppressed weapon fire pings enemy position and beginFadeTime.
            LuiCod.CG_CompassAddWeaponPingInfo(0, cg, 2, 1, new Vector3(-210.0f, 310.0f, 0.0f), 200, isSuppressedFire: false);
            rig.CheckEqual(enemy.beginFadeTime, 5200, "unsuppressed fire sets beginFadeTime = time + 200");
            rig.CheckEqual(enemy.beginShoutCasterFadeTime, 5200, "unsuppressed fire sets beginShoutCasterFadeTime");
            rig.CheckEqual(enemy.lastEnemyPos[0], -210.0f, "unsuppressed fire updates lastEnemyPos.x");
            rig.CheckEqual(enemy.lastEnemyPos[1], 310.0f, "unsuppressed fire updates lastEnemyPos.y");

            // 3. Suppressed weapon fire does NOT update beginFadeTime or lastEnemyPos.
            cg.time = 6000;
            LuiCod.CG_CompassAddWeaponPingInfo(0, cg, 2, 1, new Vector3(-500.0f, 600.0f, 0.0f), 200, isSuppressedFire: true);
            rig.CheckEqual(enemy.beginFadeTime, 5200, "suppressed fire keeps prior beginFadeTime");
            rig.CheckEqual(enemy.beginShoutCasterFadeTime, 6200, "suppressed fire still updates shoutcaster fade time");
            rig.CheckEqual(enemy.lastEnemyPos[0], -210.0f, "suppressed fire does not overwrite lastEnemyPos.x");

            // 4. Hardcore (matchUIVisibilityFlags 0x200) without UAV/VSAT suppresses enemy fire ping.
            cg.time = 7000;
            cg.matchUIVisibilityFlags = 0x200u;
            LuiCod.CG_CompassAddWeaponPingInfo(0, cg, 2, 1, new Vector3(-700.0f, 800.0f, 0.0f), 200, isSuppressedFire: false);
            rig.CheckEqual(enemy.beginFadeTime, 5200, "hardcore without radar suppresses enemy weapon ping");

            // 5. VSAT (satelliteTypeEnabled != 0) pings enemy via CG_CompassUpdatePlayers.
            cg.matchUIVisibilityFlags = 0;
            cg.predictedPlayerState.satelliteTypeEnabled = 1;
            cg.time = 6200;
            cg.clientEntities[2].poseOrigin = new Vector3(-250.0f, 350.0f, 0.0f);
            LuiCod.CG_CompassUpdatePlayers(0, cg);
            rig.CheckEqual(enemy.beginSatelliteFadeTime, 6200, "VSAT updates beginSatelliteFadeTime");
            rig.CheckEqual(enemy.sattelitePingYaw, 180.0f, "VSAT captures enemy yaw");
            rig.CheckEqual(enemy.lastEnemyPos[0], -500.0f, "VSAT updates lastEnemyPos from prior pos");
        }
        finally
        {
            engine.cgArray = savedCg;
            LuiCod.WeaponPerksOverride = savedOverride;
        }
    }
}
