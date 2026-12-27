using System.Numerics;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

// The weapon hint owner draws of the legacy HUD menus (GHudOwnerDrawWeaponHints.cs): 71, 311, 378, 404, 364, 365,
// 366..368 and 371 / 372 / 375.
internal static class T6LegacyHudWeaponHintTests
{
    [HudSuite("legacy-hud-weaponhints")]
    static void WeaponHints(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var savedDefs = (uint[])engine.Weapons.bg_weaponVariantDefs.Clone();
        var savedEntityWeapon = engine.CgameEntityNextWeapon;
        var savedVehicle = engine.CgameEntityVehicleDef;
        int savedMigration = engine.clientMigrationState;
        uint savedDefaultAttachment = engine.Weapons.bg_weaponAttachmentDefault;
        var breathDvar = Dvars.Current.Dvar_FindVar("cg_drawBreathHint"u8);
        void Breath(bool on) => Dvars.Current.Dvar_SetBoolFromSource(breathDvar!, on, DvarSetSource.Internal);
        try
        {
            Dvars.Current.CG_RegisterHudDvars_desc();
            var z = rig.Game.Database.Memory;
            rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
            if (engine.Weapons.bg_weaponVariantDefs[0] == 0)
                engine.Weapons.bg_weaponVariantDefs[0] = rig.Game.Database.Find(XAssetType.Weapon, "none")?.Header ?? 0;
            // BG_ClearWeaponDef (00707820) loads the default attachment; the rig's client registry is not initialised.
            if (engine.Weapons.bg_weaponAttachmentDefault == 0)
                engine.Weapons.bg_weaponAttachmentDefault = rig.Game.Database.Find(XAssetType.Attachment, "defaultattachment")?.Header ?? 0;
            uint Def(uint weapon) => z.U32(rig.Game.WeaponRegistry.bg_weaponVariantDefs[weapon & 0xff] + L.WeaponVariantDef.weapDef);
            uint Find(Func<uint, bool> wanted, params string[] names)
            {
                foreach (string name in names)
                {
                    uint candidate = rig.Game.G_GetWeaponForFullName(name);
                    if (candidate != 0 && wanted(candidate)) return candidate;
                }
                return 0;
            }
            // A weapon of a guidance type: the first weapon asset of the zones with it, registered by name.
            uint Guided(int type)
            {
                foreach (var asset in rig.Game.Database.AssetsOfType(XAssetType.Weapon))
                {
                    if (z.I32(z.U32(asset.Header + L.WeaponVariantDef.weapDef) + L.WeaponDef.guidedMissileType) != type) continue;
                    uint weapon = rig.Game.G_GetWeaponForFullName(asset.Name);
                    if (weapon != 0) return weapon;
                }
                return 0;
            }

            var cg = engine.cgArray = new LuiCodCgame { time = 1000 };
            var ps = cg.predictedPlayerState;
            ps.image = new byte[GL.playerState_s.Size];
            var rect = new LuiCodHudDraw.Rect(0, 100, 40, 20, 7, 5);
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
            int Count(Action body)
            {
                sink.Clear();
                body();
                return sink.Count(LuiRenderCommandKind.DrawUIQuads);
            }

            // ---- 71: the hold breath hint ----
            uint sniper = Find(w => z.U8(Def(w) + L.WeaponDef.bHoldBreathToSteady) != 0 && LuiCod.VisOverlayReticle(w) != 0,
                "dsr50_mp", "svu_mp", "ballista_mp", "as50_mp");
            rig.Check(sniper != 0, "the registry has a scoped rifle that holds its breath to steady");
            int HoldBreath() => Count(() => draw.CG_DrawHoldBreathHint(0, rect, font, 0.35f, 3));
            if (sniper != 0)
            {
                ps.weapon = sniper; ps.fWeaponPosFrac = 1.0f;
                rig.Check(HoldBreath() > 0, "fully scoped with a sniper rifle: the hint draws");
                ps.fWeaponPosFrac = 0.9f;
                rig.Check(HoldBreath() == 0, "not fully in ADS: no hint");
                ps.fWeaponPosFrac = 1.0f; ps.weapFlags = 4;
                rig.Check(HoldBreath() == 0, "weapFlags 4 (the breath is held): no hint");
                ps.weapFlags = 0; ps.eFlags = 0x4000;
                rig.Check(HoldBreath() == 0, "in a vehicle or on a turret (eFlags 0x4300): no hint");
                ps.eFlags = 0; engine.clientMigrationState = 1;
                rig.Check(HoldBreath() == 0, "during a host migration: no hint");
                engine.clientMigrationState = 0;
                Breath(false);
                rig.Check(HoldBreath() == 0, "cg_drawBreathHint 0: no hint");
                Breath(true);
                // 404: the airburst hint has the same weapon tests without the breath ones.
                ps.weapFlags = 4;
                rig.Check(Count(() => draw.CG_DrawAirburstMarkHint(0, rect, font, 0.35f, 3)) > 0, "the airburst hint draws for a scoped weapon");
                ps.weapFlags = 0; ps.fWeaponPosFrac = 0.5f;
                rig.Check(Count(() => draw.CG_DrawAirburstMarkHint(0, rect, font, 0.35f, 3)) == 0, "and not out of ADS");
                ps.fWeaponPosFrac = 1.0f;
                // 311: only a variable zoom scope has three different zoom fields of view.
                var (f1, f2, f3) = LuiCod.VisAdsZoomFov(sniper);
                bool variable = f1 != f2 || f2 != f3;
                rig.Check((Count(() => draw.CG_DrawHoldBreathZoomHint(0, rect, font, 0.35f, 3)) > 0) == variable,
                    $"the zoom hint draws exactly when the zoom fields of view differ ({f1}, {f2}, {f3})");
                uint zoom = Find(w => { var (a, b, c) = LuiCod.VisAdsZoomFov(w); return (a != b || b != c) && LuiCod.VisOverlayReticle(w) != 0; },
                    "dsr50_mp+vzoom", "svu_mp+vzoom", "ballista_mp+vzoom", "as50_mp+vzoom");
                rig.Check(zoom != 0, "the registry resolves a rifle with the variable zoom scope");
                if (zoom != 0)
                {
                    ps.weapon = zoom;
                    rig.Check(Count(() => draw.CG_DrawHoldBreathZoomHint(0, rect, font, 0.35f, 3)) > 0, "the variable zoom scope draws the zoom hint");
                }
            }
            uint rifle = Find(w => LuiCod.VisOverlayReticle(w) == 0, "an94_mp", "m16_mp", "tar21_mp");
            if (rifle != 0)
            {
                ps.weapon = rifle; ps.fWeaponPosFrac = 1.0f;
                rig.Check(HoldBreath() == 0, "a rifle without an overlay reticle draws no breath hint");
            }

            // ---- 378: the turret placement hint ----
            int Turret() => Count(() => draw.CG_DrawTurretPlaceHint(0, rect, font, 0.35f, 3));
            ps.weapFlags = 0;
            rig.Check(Turret() == 0, "no turret in hand: nothing");
            ps.weapFlags = 0x1000000;
            rig.Check(Turret() > 0, "placing a turret: the place hint");
            ps.weapFlags = 0x3000000;
            rig.Check(Turret() > 0, "an invalid spot: the invalid location text");
            ps.weapFlags = 0;

            // ---- 364 / 365: the remote missile and guided missile hints ----
            uint remote = Guided(2), tv = Guided(6);
            Console.WriteLine($"weapon hints: wire-guided weapon 0x{remote:x}, TV-guided weapon 0x{tv:x}");
            rig.Check(remote != 0 || tv != 0, "the zones have a guided weapon (guidedMissileType 2 or 6)");
            // The copy of the registry above predates these registrations.
            rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
            int Boost() => Count(() => draw.CG_DrawMissileBoostHints(0, rect, font, 0.35f, 3));
            int Steer() => Count(() => draw.CG_DrawMissileSteerHints(0, rect, font, 0.35f, 3));
            engine.CgameEntityNextWeapon = entity => entity == 300 ? remote : null;
            ps.weapon = rifle; ps.viewlockedEntNum = 0x3ff;
            rig.Check(Boost() == 0 && Steer() == 0, "on foot: no missile hint");
            if (remote != 0)
            {
                ps.eFlags2 = 0x10000000; ps.viewlockedEntNum = 300;
                rig.Check(Boost() > 0, "view-locked to a wire-guided missile: the remote boost hint");
                ps.viewlockedEntNum = 301;
                rig.Check(Boost() == 0, "a view-locked entity outside the snapshot: no hint");
                ps.viewlockedEntNum = 0x3ff; ps.eFlags2 = 0;
            }
            if (tv != 0)
            {
                ps.weapon = tv; ps.eFlags2 = 0x40000;
                rig.Check(Boost() > 0 && Steer() > 0, "flying a TV-guided missile: the boost and detonate hints");
                Breath(false);
                rig.Check(Boost() == 0 && Steer() > 0, "cg_drawBreathHint gates the boost hint, not the detonate hint");
                // ---- 366..368: the guided missile info lines ----
                rig.Check(Count(() => draw.CG_DrawGuidedMissileInfo(0, rect, font, 0.35f, 3, 0)) == 0, "cg_drawBreathHint 0: no info");
                Breath(true);
                for (int type = 0; type < 3; ++type)
                {
                    int line = type;
                    rig.Check(Count(() => draw.CG_DrawGuidedMissileInfo(0, rect, font, 0.35f, 3, line)) > 0, $"info line {type} draws");
                }
                rig.Check(Count(() => draw.CG_DrawGuidedMissileInfo(0, rect, font, 0.35f, 3, 3)) == 0, "another type draws nothing");
                ps.eFlags2 = 0; ps.fWeaponPosFrac = 0.9f;
                rig.Check(Count(() => draw.CG_DrawGuidedMissileInfo(0, rect, font, 0.35f, 3, 0)) == 0, "not flying and under 95 % ADS: nothing");
                ps.fWeaponPosFrac = 0.96f;
                rig.Check(Count(() => draw.CG_DrawGuidedMissileInfo(0, rect, font, 0.35f, 3, 0)) > 0, "the launcher held at 95 % ADS draws the info");
            }
            ps.eFlags2 = 0; ps.weapon = rifle;

            // The distances.
            cg.refdefVieworg[0] = 100; cg.refdefVieworg[1] = 0; cg.refdefVieworg[2] = 0;
            ps.origin[0] = 100; ps.origin[1] = 30; ps.origin[2] = 40;
            rig.Check(LuiCodHudDraw.GuidedMissileDistanceFromOwner(cg) == 50.0f, "the distance from the owner is view to player");
            ps.pm_type = 10;
            rig.Check(LuiCodHudDraw.GuidedMissileDistanceFromOwner(cg) == 0.0f, "0 for a dead player");
            ps.pm_type = 0;
            cg.clientNum = 0; cg.clientinfo[0].team = 1;
            rig.Check(LuiCodHudDraw.GuidedMissileDistanceToTarget(cg) == 0.0f, "no enemy in the snapshot: 0");
            void Player(int slot, int team, Vector3 origin, uint lerpFlags = 0)
            {
                cg.clientEntities[slot].flags378 |= 2; cg.clientEntities[slot].nextStateType = 1;
                cg.clientEntities[slot].nextStateLerpEFlags = lerpFlags; cg.clientEntities[slot].poseOrigin = origin;
                cg.clientinfo[slot].team = team;
            }
            Player(1, 1, new(110, 0, 0));                       // a team mate, closest
            Player(2, 2, new(400, 0, 0));                       // an enemy at 300
            Player(3, 2, new(300, 0, 0));                       // an enemy at 200
            Player(4, 2, new(150, 0, 0), 0x40000);              // an enemy with eFlags 0x40000: skipped
            rig.Check(LuiCodHudDraw.GuidedMissileDistanceToTarget(cg) == 200.0f, "the nearest enemy player, team mates and flagged players skipped");
            cg.clientinfo[0].team = 0; cg.clientinfo[1].team = 0;
            rig.Check(LuiCodHudDraw.GuidedMissileDistanceToTarget(cg) == 10.0f, "team 0 (free for all): everyone is a target");

            // ---- 371 / 372 / 375: the RC bomb hints ----
            int Rc(int id) => Count(() => draw.CG_DrawRCBombHints(0, rect, font, 0.35f, 3, id));
            engine.CgameEntityVehicleDef = null;
            rig.Check(Rc(371) == 0, "on foot: no RC hint (the vehicle definition is not read)");
            ps.eFlags = 0x4000; ps.viewlockedEntNum = 400;
            uint trap = 0;
            try { Rc(371); } catch (HksTrapException e) { trap = e.Address; }
            rig.Check(trap == 0x006cf140, $"in a vehicle without client vehicle definitions: the trap names the lookup ({trap:x8})");
            engine.CgameEntityVehicleDef = entity => (entity == 400, 0);
            rig.Check(Rc(371) > 0 && Rc(372) > 0 && Rc(375) > 0, "a remote controlled vehicle of type 0 draws its three hints");
            rig.Check(Rc(370) == 0, "another id draws nothing");
            ps.eFlags2 = 8;
            rig.Check(Rc(371) == 0, "eFlags2 8: no hint");
            ps.eFlags2 = 0;
            engine.CgameEntityVehicleDef = _ => (true, 2);
            rig.Check(Rc(371) == 0, "a vehicle of another type: no hint");
            engine.CgameEntityVehicleDef = _ => (false, 0);
            rig.Check(Rc(371) == 0, "a vehicle that is not remote controlled: no hint");
        }
        finally
        {
            engine.cgArray = savedCg; engine.CgameEntityNextWeapon = savedEntityWeapon; engine.CgameEntityVehicleDef = savedVehicle;
            engine.clientMigrationState = savedMigration; engine.Weapons.bg_weaponAttachmentDefault = savedDefaultAttachment;
            savedDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
            if (breathDvar != null) Breath(true);
        }
    }
}
