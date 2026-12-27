using System.Buffers.Binary;
using System.Numerics;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

// The stance text, the heat / fuel gauges, the airburst read-outs (GHudOwnerDrawGauges.cs) and the target highlight
// predicates (GHudOwnerDrawTargetHighlights.cs) of the legacy HUD menus.
internal static class T6LegacyHudGaugeTests
{
    static LuiRecordedCommand[] Quads(LuiRenderRecordingSink sink) =>
        sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).ToArray();

    [HudSuite("legacy-hud-gauges")]
    static void Gauges(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var savedDefs = (uint[])engine.Weapons.bg_weaponVariantDefs.Clone();
        int savedCount = engine.Weapons.bg_numWeapons, savedFlags = engine.clientUIActiveFlags, savedMenu = engine.currentMenuType;
        var fuelVersion = Dvars.Current.Dvar_FindVar("cg_fuelHudVersion"u8);
        int savedFuelVersion = Dvars.Dvar_GetInt(fuelVersion);
        try
        {
            Dvars.Current.CG_RegisterHudDvars_desc();
            var z = rig.Game.Database.Memory;
            rig.Check(GL.playerState_s.heldWeapons == 0x248 && GL.PlayerHeldWeapon.Size == 0x1c && GL.PlayerHeldWeapon.heatPercent == 8 &&
                GL.PlayerHeldWeapon.fuelTankTime == 0xc && GL.PlayerHeldWeapon.overHeating == 0x14 && GL.playerState_s.pm_flags == 0xc &&
                GL.playerState_s.vehicleType == 0x47c, "the playerState offsets the plugin reads are the layout's");
            uint Named(string name) => rig.Game.G_GetWeaponForFullName(name);
            uint WithDef(Func<uint, bool> wanted)
            {
                foreach (var asset in rig.Game.Database.AssetsOfType(XAssetType.Weapon))
                {
                    if (!wanted(z.U32(asset.Header + L.WeaponVariantDef.weapDef))) continue;
                    uint weapon = Named(asset.Name);
                    if (weapon != 0) return weapon;
                }
                return 0;
            }
            uint rifle = Named("an94_mp");
            uint heated = WithDef(def => z.I32(def + L.WeaponDef.overheatWeapon) != 0 && z.U32(def + L.WeaponDef.hudIcon) != 0);
            uint tank = WithDef(def => z.U8(def + L.WeaponDef.fuelTankWeapon) != 0 && z.I32(def + L.WeaponDef.iTankLifeTime) > 0);
            Console.WriteLine($"gauges: overheat weapon 0x{heated:x}, fuel tank weapon 0x{tank:x}");
            rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
            engine.Weapons.bg_numWeapons = rig.Game.WeaponRegistry.bg_numWeapons;
            if (engine.Weapons.bg_weaponVariantDefs[0] == 0)
                engine.Weapons.bg_weaponVariantDefs[0] = rig.Game.Database.Find(XAssetType.Weapon, "none")?.Header ?? 0;

            var cg = engine.cgArray = new LuiCodCgame { time = 60000 };
            var ps = cg.predictedPlayerState;
            byte[] image = ps.image = new byte[GL.playerState_s.Size];
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
            var rect = new LuiCodHudDraw.Rect(10, 20, 100, 16, 5, 5);
            LuiRecordedCommand[] Run(Action body)
            {
                sink.Clear();
                body();
                return Quads(sink);
            }

            // ---- 20: the stance (the prone-blocked text) ----
            ps.weapon = rifle; ps.heldWeapons[0] = rifle;
            void PmFlags(uint flags) => BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(GL.playerState_s.pm_flags), flags);
            LuiRecordedCommand[] Stance() => Run(() => draw.CG_DrawPlayerStance(0, Vector4.One, font, 0.35f, 3));
            cg.stanceFadeTime = 60000;
            PmFlags(2);
            rig.Check(Stance().Length == 0 && cg.lastStance == 2, "no blocked stance: nothing is drawn, the stance bits are kept");
            PmFlags(0x1001);
            cg.time = 60010;
            var blocked = Stance();
            rig.Check(cg.proneBlockedEndTime == 61510 && blocked.Length > 0 && cg.lastStance == 1,
                "pm_flags 0x1000 starts the 1500 ms prone-blocked text");
            PmFlags(1);
            cg.time = 61510;
            rig.Check(Stance().Length == 0, "after 1500 ms the text is gone");
            cg.time = 60010 + 2000; PmFlags(0x1001);
            float fade = Dvars.Dvar_GetFloat(Dvars.Current.Dvar_FindVar("hud_fade_stance"u8));
            cg.stanceFadeTime = cg.time - (int)(fade * 1000) - 1;
            rig.Check(Stance().Length == 0, "once hud_fade_stance has passed since the stance last changed the HUD part is faded out");
            cg.stanceFadeTime = cg.time;
            cg.drawHud = 0;
            rig.Check(Stance().Length == 0, "without cg.drawHud nothing is drawn");
            cg.drawHud = 1;

            // ---- 7: the heat gauge ----
            LuiRecordedCommand[] Heat(bool gunner = false) => Run(() => draw.CG_DrawPlayerHeatValue(0, rect, Vector4.One, gunner));
            rig.Check(Heat().Length == 0, "a weapon that does not overheat has no heat gauge");
            if (heated != 0)
            {
                rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
                ps.weapon = heated; ps.heldWeapons[1] = heated;
                int record = GL.playerState_s.heldWeapons + GL.PlayerHeldWeapon.Size;
                BinaryPrimitives.WriteSingleLittleEndian(image.AsSpan(record + GL.PlayerHeldWeapon.heatPercent), 50.0f);
                var half = Heat();
                rig.Check(half.Length == 2, $"at 50 % heat: the icon and the heat bar ({half.Length} quads)");
                if (half.Length == 2)
                    rig.Check(half[1].St![2] == 0.5f && half[1].Xyz![3] - half[1].Xyz![0] == (half[0].Xyz![3] - half[0].Xyz![0]) * 0.5f,
                        "the bar is half the icon, drawn with half its texture");
                image[record + GL.PlayerHeldWeapon.overHeating] = 1;
                rig.Check(Heat().Length == 3 && cg.overheatFlashTime == cg.time, "an overheating weapon adds the yellow flash and starts its timer");
                image[record + GL.PlayerHeldWeapon.overHeating] = 0;
                rig.Check(Heat(gunner: true).Length == 0, "the vehicle gunner gauge is not the on-foot one");
                ps.eFlags = 0x300;
                uint trap = 0;
                try { Heat(); } catch (HksTrapException e) { trap = e.Address; }
                rig.Check(trap == 0x007ab5b3, "on a turret the gauge needs the turret centity: a trap");
                ps.eFlags = 0;
                engine.clientUIActiveFlags |= 8; engine.currentMenuType = 3;
                rig.Check(draw.OwnerDrawGaugesHidden(), "client UI flag 8 with menu type 3 hides the gauges (CG_OwnerDraw)");
                engine.clientUIActiveFlags = savedFlags; engine.currentMenuType = savedMenu;
            }

            // ---- 11 / 130: the fuel gauge and the fuel percentage ----
            LuiRecordedCommand[] Fuel() => Run(() => draw.CG_DrawPlayerFuelAmmoValue(0, rect, Vector4.One));
            LuiRecordedCommand[] Percent() => Run(() => draw.CG_DrawFuelTankPercentage(0, rect, font, 0.35f, Vector4.One, 3, 0, 0));
            ps.weapon = rifle;
            rig.Check(Fuel().Length == 0 && Percent().Length == 0, "a weapon without a fuel tank draws neither");
            if (tank != 0)
            {
                rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
                engine.Weapons.bg_numWeapons = rig.Game.WeaponRegistry.bg_numWeapons;
                uint def = z.U32(rig.Game.WeaponRegistry.bg_weaponVariantDefs[tank & 0xff] + L.WeaponVariantDef.weapDef);
                int life = z.I32(def + L.WeaponDef.iTankLifeTime);
                ps.weapon = tank; ps.heldWeapons[2] = tank;
                int record = GL.playerState_s.heldWeapons + 2 * GL.PlayerHeldWeapon.Size;
                BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(record + GL.PlayerHeldWeapon.fuelTankTime), life / 4);
                Dvars.Current.Dvar_SetIntFromSource(fuelVersion, 0, DvarSetSource.Internal);
                rig.Check(Fuel().Length == 2 && Percent().Length == 0, "cg_fuelHudVersion 0: the fuel gauge (icon and used part), no percentage");
                Dvars.Current.Dvar_SetIntFromSource(fuelVersion, 1, DvarSetSource.Internal);
                bool suppressed = z.U8(def + L.WeaponDef.suppressAmmoReserveDisplay) != 0;
                rig.Check(Fuel().Length == 0 && (Percent().Length > 0) == !suppressed, "cg_fuelHudVersion 1: the percentage instead of the gauge");
            }

            // ---- 402 / 403 / 405: the airburst read-outs ----
            uint digits = engine.Assets!.RegisterMaterial("white").Header;
            cg.crosshairTraceDistance = 5001;                   // 127.03 m (5000 units are 126.99999 m: 126)
            var current = Run(() => draw.CG_DrawAirburstCurrentDistance(0, rect, Vector4.One, digits));
            rig.Check(current.Length == 3, $"127 metres is three digits ({current.Length})");
            if (current.Length == 3)
                rig.Check(MathF.Abs(current[0].St![0] - 0.7f) < 1e-6f && MathF.Abs(current[1].St![0] - 0.2f) < 1e-6f &&
                    MathF.Abs(current[2].St![0] - 0.1f) < 1e-6f, "the digits come last first, each a tenth of the strip");
            cg.crosshairTraceDistance = 0;
            rig.Check(Run(() => draw.CG_DrawAirburstCurrentDistance(0, rect, Vector4.One, digits)).Length == 1, "0 is one digit");
            cg.airburstMarkDistance = 394;                      // 10.0076 m -> 10
            cg.airburstMarkEndTime = cg.time - 100;
            var marked = Run(() => draw.CG_DrawAirburstMarkDistance(0, rect, Vector4.One, digits));
            rig.Check(marked.Length == 2 && (marked[0].Colors![0] & 0xffffff) != 0xffffff, "a fresh mark is two digits in the flash colour");
            cg.airburstMarkEndTime = cg.time - 1000;
            marked = Run(() => draw.CG_DrawAirburstMarkDistance(0, rect, Vector4.One, digits));
            rig.Check(marked.Length == 2 && (marked[0].Colors![0] & 0xffffff) == 0xffffff, "after cg_airburstLaseFlashTime it takes the item's colour");
            LuiRecordedCommand[] Timer() => Run(() => draw.CG_DrawAirburstMarkTimer(0, rect, digits, Vector4.One));
            cg.airburstMarkInProgress = 0;
            rig.Check(Timer().Length == 0, "no mark in progress: no timer");
            cg.airburstMarkInProgress = 1; cg.airburstMarkStartTime = cg.time - 250;        // half of cg_airburstLaseTime 0.5 s
            var timer = Timer();
            rig.Check(timer.Length == 1 && timer[0].St![7] == 0.5f, "half way through the lase the timer bar is half");
            cg.airburstMarkStartTime = cg.time - 600;
            rig.Check(Timer().Length == 0, "past the lase time: no timer");

            // ---- 335 / 410, 391, 409: the target highlight predicates ----
            ps.weapon = rifle; ps.eFlags = 0; ps.eFlags2 = 0; ps.linkFlags = 0; ps.viewlockedEntNum = 0x3ff;
            cg.nextSnap = new LuiCodSnapshot();
            cg.nextSnap.ps.image = new byte[GL.playerState_s.Size];
            rig.Check(!draw.ShouldDrawPlayerTargetHighlights(cg) && !draw.ShouldDrawPlayerTargetHighlightsFriendlies(cg) &&
                !draw.ShouldDrawPlayerLineOfSightTargetHighlights(cg), "on foot no highlight predicate holds");
            rig.Check(Run(() => draw.CG_DrawTargetHighlights(0, digits, Vector4.One)).Length == 0 &&
                Run(() => draw.CG_DrawTargetHighlightsFriendly(0, digits, Vector4.One)).Length == 0 &&
                Run(() => draw.CG_DrawPlayerTargetHighlightsLineOfSight(0, digits, Vector4.One)).Length == 0, "and the three draws return");
            ps.linkFlags = 4;
            rig.Check(draw.ShouldDrawPlayerTargetHighlights(cg) && draw.ShouldDrawPlayerTargetHighlightsFriendlies(cg) &&
                draw.ShouldDrawPlayerLineOfSightTargetHighlights(cg), "linkFlags 4 without a view-locked entity: all three hold");
            ps.otherFlags = 0x40;
            rig.Check(draw.ShouldDrawPlayerTargetHighlights(cg), "tu11_cg_killstreak_target_diamond_when_emped keeps them under an EMP");
            ps.otherFlags = 0;
            ps.linkFlags = 0; ps.eFlags2 = 0x10000000; ps.viewlockedEntNum = 500;
            engine.CgameEntityNextType = entity => entity == 500 ? (short)14 : null;
            rig.Check(draw.ShouldDrawPlayerTargetHighlights(cg), "a remote-controlled view locked to an entity holds");
            cg.inKillCam = 1; cg.killCamEntity = 501;
            rig.Check(!draw.ShouldDrawPlayerTargetHighlights(cg) && !draw.ShouldDrawPlayerTargetHighlightsFriendlies(cg) &&
                !draw.ShouldDrawPlayerLineOfSightTargetHighlights(cg), "not in the killcam of another entity");
            cg.inKillCam = 0; cg.killCamEntity = 0x3ff;
            engine.CgameEntityNextType = _ => 4;
            rig.Check(!draw.ShouldDrawPlayerLineOfSightTargetHighlights(cg) && draw.ShouldDrawPlayerTargetHighlights(cg),
                "the line-of-sight highlights are off while locked to a missile");
            ps.eFlags = 0x300;
            rig.Check(!draw.ShouldDrawPlayerTargetHighlights(cg), "not on a turret");
            ps.eFlags = 0x4000;
            rig.Check(!draw.ShouldDrawPlayerTargetHighlights(cg) && !draw.ShouldDrawPlayerTargetHighlightsFriendlies(cg),
                "in a vehicle of type 0 neither the enemy nor the friendly highlights hold");
            ps.eFlags = 0; ps.viewlockedEntNum = 0x3ff;
            uint body = 0;
            try { draw.CG_DrawTargetHighlights(0, digits, Vector4.One); } catch (HksTrapException e) { body = e.Address; }
            rig.Check(body == 0x007b4692, $"a true predicate reaches the unported highlight body: a trap that names it ({body:x8})");
        }
        finally
        {
            engine.cgArray = savedCg; engine.CgameEntityNextType = null;
            engine.clientUIActiveFlags = savedFlags; engine.currentMenuType = savedMenu;
            savedDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0); engine.Weapons.bg_numWeapons = savedCount;
            Dvars.Current.Dvar_SetIntFromSource(fuelVersion, savedFuelVersion, DvarSetSource.Internal);
        }
    }
}
