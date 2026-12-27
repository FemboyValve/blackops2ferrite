using System.Numerics;

namespace T6.Game;

internal static class GBotSteeringTests
{
    [HudSuite("botsteering")]
    static void RecoilOwnership(T6HudRig rig)
    {
        using var isolate = rig.Isolate();
        T6ServerGame game = rig.Game;
        rig.ConnectPlayer(0, 1);
        uint client = T6GameMemory.Client(0), entity = T6GameMemory.Ent(0);
        const uint record = 0x7ff80000;
        game.mem.MapGlobal(record, 0x510, "bot recoil ownership fixture");
        game.mem.U32(record) = entity;
        game.mem.U32(client + GL.playerState_s.weapon) = 0;
        game.mem.U32(client + GL.playerState_s.weapFlags) = 0;
        game.mem.I32(client + GL.playerState_s.weaponstate) = 0;
        game.mem.F32(client + GL.playerState_s.viewangles) = 12;
        game.mem.F32(client + GL.playerState_s.viewangles + 4) = -179;
        game.mem.F32(record + 0xa8) = -40;
        game.mem.F32(record + 0xac) = 70;
        game.mem.F32(record + 0x4fc) = 1;
        game.Bot_KickAngles(record, client);
        rig.Check(game.mem.F32(record + 0xa8) == 12 && game.mem.F32(record + 0xac) == -179,
            "settled pitch/yaw adopt actual player view despite retained roll kick");
        game.mem.F32(record + 0xa8) = -40;
        game.mem.F32(record + 0xac) = 70;
        game.mem.F32(record + 0x4f4) = 9;
        game.Bot_KickAngles(record, client);
        rig.Check(game.mem.F32(record + 0xa8) == -40 && game.mem.F32(record + 0xac) == 70,
            "active pitch recoil retains its own steering integration basis");
        game.mem.F32(record + 0x4f4) = 0;
        game.mem.F32(record + 0x500) = 0;
        game.mem.F32(record + 0x4f8) = 0;
        game.mem.F32(record + 0x504) = 0;
        game.mem.F32(client + GL.playerState_s.viewangles + 4) = 145;
        game.Bot_KickAngles(record, client);
        rig.Check(game.mem.F32(record + 0xac) == 145, "settling adopts the latest player yaw");

        uint pistol = game.G_GetWeaponForFullName("fiveseven_mp");
        uint frag = game.G_GetWeaponForFullName("frag_grenade_mp");
        var ps = new T6PlayerState { WeaponData = pistol, OffHandWeaponData = frag,
            Weaponstate = 0x16, WeapFlags = 2, FWeaponPosFrac = 0 };
        rig.Check(T6ServerGame.BotRecoilCenter(game.WeaponDefs, ps)
            == game.WeaponDefs.Variant(frag).fHipViewKickCenterSpeed,
            "offhand state centers the model in hand instead of the retained primary weapon");
        ps.WeapFlags = 0; ps.Weaponstate = 0; ps.FWeaponPosFrac = 1;
        ps.ViewHeightTarget = 11; ps.Waterlevel = 0;
        var variant = game.WeaponDefs.Variant(pistol);
        var def = game.WeaponDefs.Def(pistol);
        rig.Check(T6ServerGame.BotRecoilCenter(game.WeaponDefs, ps)
            == variant.fAdsViewKickCenterSpeed * def.fAdsViewKickCenterProneScale,
            "ADS prone centering follows actual effective stance without pm flag shortcuts");
        ps.ViewHeightTarget = 40;
        rig.Check(T6ServerGame.BotRecoilCenter(game.WeaponDefs, ps)
            == variant.fAdsViewKickCenterSpeed * def.fAdsViewKickCenterDuckedScale,
            "ADS crouched centering follows view height");
    }

    [HudSuite("botsteering")]
    static void OriginalTurnRates(T6HudRig rig)
    {
        // Captured by bot_full_steering_client_oracle.py from the unchanged client,
        // including ApplyTurnRates and LinearTrack rather than an intercepted call.
        (float AP, float AY, float P, float Y, float Ads, uint PV, uint YV, uint PB, uint YB)[] cases =
        [
            (0, 0, -85, 0, 0, 1114636288, 0, 3265527808, 0),
            (-85, 0, 0, 0, 0, 1114636288, 0, 3225419776, 0),
            (10, 45, 0, 0, 1, 1110823284, 1114636288, 1074885725, 1077936128),
            (0, -179, 0, 179, 0, 0, 1090518904, 0, 1127442022),
            (25, 40, 1, -2, 0.35f, 1114636288, 1114636288, 1082130432, 1065353216),
            (10, 5, 0, 0, 0, 1109393408, 1095394470, 1073741824, 1059187231),
        ];
        foreach (var c in cases)
        {
            float pv = 0, yv = 0, p = c.P, y = c.Y;
            T6BotSteering.Update(c.AP, c.AY, c.Ads, T6BotSteering.Rate(90, 55, c.Ads),
                T6BotSteering.Rate(260, 90, c.Ads), 1, true, true, 1200, ref pv, ref yv, ref p, ref y);
            rig.Check(BitConverter.SingleToUInt32Bits(pv) == c.PV, $"native full steering pitch velocity {c}");
            rig.Check(BitConverter.SingleToUInt32Bits(yv) == c.YV, $"native full steering yaw velocity {c}");
            rig.Check(BitConverter.SingleToUInt32Bits(p) == c.PB, $"native full steering pitch output {c}");
            rig.Check(BitConverter.SingleToUInt32Bits(y) == c.YB, $"native full steering yaw output {c}");
        }
        (int Length, float Distance, bool Look, float Desired, float Base, int Speed)[] speeds =
        [(0,999,false,0,0,0),(1,32,false,0,0,63),(1,48,false,0,0,95),(1,80,false,35,0,63),
            (1,80,false,1,0,125),(1,80,true,90,0,127),(1,63.99f,false,179,-179,123)];
        foreach (var c in speeds)
            rig.Check(T6ServerGame.BotMaxSpeed(c.Length,c.Distance,c.Look,c.Desired,c.Base) == c.Speed, $"native maximum speed {c}");
        var cmd = new T6UserCmd { AnglesPitch = 100, AnglesYaw = 200, AnglesRoll = 300 };
        rig.Check(cmd.Copy().AnglesRoll == 300, "complete owned native command preserves roll");
        using var isolate = rig.Isolate();
        rig.ConnectPlayer(0, 1);
        uint entity = T6GameMemory.Ent(0);
        rig.Game.mem.F32(entity + GE.r_currentAngles) = -30;
        rig.Game.mem.F32(entity + GE.r_currentAngles + 4) = 90;
        rig.Game.mem.F32(entity + GE.r_currentAngles + 8) = 0;
        cmd.AnglesYaw = T6Angles.AngleToUserCmd(0);
        rig.Game.TestBotProjectMovement(entity, new Vector3(0, 0, 1), 127, cmd);
        rig.Check(cmd.Forwardmove == 63 && cmd.Rightmove == 0,
            "retained full entity axes project elevated direction even when outgoing yaw differs");
        rig.Game.mem.F32(entity + GE.r_currentAngles) = 0;
        rig.Game.TestBotProjectMovement(entity, new Vector3(1, 0, 0), 127, cmd);
        rig.Check(cmd.Forwardmove == 0 && cmd.Rightmove == 127,
            "source entity yaw90 projects world +X to right; outgoing command yaw0 is not the basis");
    }
}
