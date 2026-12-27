using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

// Owner draw 72 of the legacy HUD menus: CG_DrawCursorhint (t6mp 007ad9c0) and what it calls.
internal static class T6LegacyHudCursorHintTests
{
    [HudSuite("legacy-hud-cursorhint")]
    static void CursorHint(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var savedWeapon = engine.CgameEntityNextWeapon;
        var savedRetained = engine.CgameEntityRetainedWeapon;
        uint savedWeapon0 = engine.Weapons.bg_weaponVariantDefs[0];
        try
        {
            // ---- t6mp 006eb040: the fade fraction ----
            rig.Check(LuiCodHudDraw.FadeFraction(1000, 1000, 100, 100) == 1.0f, "a fresh hint is opaque (the whole fade is left)");
            rig.Check(LuiCodHudDraw.FadeFraction(1040, 1000, 100, 100) == 0.6f, "40 ms in, 60 of the 100 ms are left");
            rig.Check(LuiCodHudDraw.FadeFraction(1100, 1000, 100, 100) == 0.0f, "at the end the fraction is 0");
            rig.Check(LuiCodHudDraw.FadeFraction(1500, 1000, 2000, 100) == 1.0f, "a use string (2000 ms) holds until its last 100 ms");
            rig.Check(LuiCodHudDraw.FadeFraction(1200, 1000, 100, 0) == 1.0f, "no fade time: always 1");

            // ---- t6mp 008976a0: SEH_GetBindingForDirective ----
            string unbound = Encoding.Latin1.GetString(draw.SEH_GetBindingForDirective(0, "+no_such_command"u8));
            rig.Check(unbound.EndsWith("(+no_such_command)", StringComparison.Ordinal), $"an unbound directive is KEY_UNBOUND(directive): '{unbound}'");
            string primary = Encoding.Latin1.GetString(draw.SEH_GetBindingForDirective(0, "primary"u8));
            rig.Check(primary.Length != 0 && !primary.Contains('('), $"the 'primary' directive is the select button of the input device: '{primary}'");

            // ---- the draw ----
            var cg = engine.cgArray = new LuiCodCgame { time = 5000 };
            cg.nextSnap = new LuiCodSnapshot();
            byte[] ps = cg.predictedPlayerState.image = new byte[GL.playerState_s.Size];
            void Hint(int hint, int hintString, int entity = 0x3ff, byte weapon = 0)
            {
                BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.cursorHint), hint);
                BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.cursorHintString), hintString);
                BinaryPrimitives.WriteInt32LittleEndian(ps.AsSpan(GL.playerState_s.cursorHintEntIndex), entity);
                ps[GL.playerState_s.cursorHintWeapon] = weapon;
            }
            rig.Check(GL.playerState_s.cursorHint == 0x494 && GL.playerState_s.cursorHintString == 0x498 &&
                GL.playerState_s.cursorHintEntIndex == 0x49c && GL.playerState_s.cursorHintWeapon == 0x4a0,
                "the playerState offsets the plugin reads are the layout's");
            var rect = new LuiCodHudDraw.Rect(-20, 70, 40, 40, 9, 9);
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
            rig.Check(font != 0, "the HUD font resolves");
            int Draw()
            {
                sink.Clear();
                draw.CG_DrawCursorhint(0, rect, font, 0.35f, Vector4.One, 0);
                return sink.Count(LuiRenderCommandKind.DrawUIQuads);
            }

            Hint(0, -1);
            rig.Check(Draw() == 0 && cg.cursorHintIcon == 0, "without a hint nothing is drawn (the alpha fades from a zero fade time to 0)");

            // The activate hint with a hint string configstring.
            engine.gameState.Modified(0x188 + 5, "Press ^3[{+activate}]^7 to test"u8);
            Hint(3, 5);
            int quads = Draw();
            rig.Check(quads > 0 && cg.cursorHintIcon == 3 && cg.cursorHintString == 5 && cg.cursorHintTime == 5000 && cg.cursorHintFade == 100,
                $"007ad6a0 latches the hint and its text is drawn ({quads} quads)");
            Hint(0, -1);
            cg.time = 5050;
            rig.Check(Draw() > 0 && cg.cursorHintIcon == 3, "the hint stays for its fade after the player state drops it");
            cg.time = 5100;
            rig.Check(Draw() == 0 && cg.cursorHintIcon == 0, "at the end of the fade the icon is cleared");

            // A use string (hint 2) holds 2000 ms.
            cg.time = 6000;
            Hint(2, 5);
            rig.Check(Draw() > 0 && cg.cursorHintFade == 2000, "hint 2 fades over 2000 ms");
            cg.serverVisibilityBits = 0x200;
            rig.Check(Draw() == 0, "hardcore (0048c430) shows the activate hint only");
            cg.serverVisibilityBits = 0;
            Hint(2, -1);
            cg.time = 6001;
            rig.Check(Draw() == 0, "a use-string hint without a string index draws nothing");

            // A hint icon without a registered material (cgMedia.hintMaterials 0..5 are NULL in t6mp).
            Hint(4, -1);
            rig.Check(Draw() == 0, "hint 4 has no material: nothing is drawn");
            cg.nextSnap.ps.otherFlags = 0x8;
            Hint(3, 5);
            rig.Check(Draw() == 0, "a spectating snapshot (otherFlags 0x18) draws no activate / weapon hint");
            cg.nextSnap.ps.otherFlags = 0;
            cg.renderingThirdPersonMode = 1;
            cg.cursorHintIcon = 0; cg.cursorHintFade = 0;
            rig.Check(Draw() == 0, "in third person (the killcam entity camera) the hint is not latched");
            cg.renderingThirdPersonMode = 0;

            // ---- the weapon hint: the weapon's hud icon and the pickup string ----
            var z = rig.Game.Database.Memory;
            uint weapon = 0;
            foreach (string name in new[] { "an94_mp", "m16_mp", "fiveseven_mp", "870mcs_mp", "smaw_mp" })
            {
                uint candidate = rig.Game.G_GetWeaponForFullName(name);
                if (candidate == 0 || weapon != 0) continue;
                uint def = z.U32(rig.Game.WeaponRegistry.bg_weaponVariantDefs[candidate & 0xff] + L.WeaponVariantDef.weapDef);
                if (z.U32(def + L.WeaponDef.hudIcon) != 0 && z.I32(def + L.WeaponDef.inventoryType) == 0 && z.I32(def + L.WeaponDef.weapClass) != 7)
                    weapon = candidate;
            }
            rig.Check(weapon != 0, "the server registry has a primary weapon with a hud icon");
            if (weapon == 0) return;
            // The client registry of the rig is empty: it gets the same definitions the listen client shares with the game.
            var savedDefs = (uint[])engine.Weapons.bg_weaponVariantDefs.Clone();
            var savedQueries = engine.HudWeaponQueries;
            engine.HudWeaponQueries = new T6HudWeaponQueries(rig.Game.WeaponDefs, rig.Game.LiveWeaponDvars.Values);
            try
            {
                rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
                // Weapon 0 is the default weapon, as BG_ClearWeaponDef (00707820) leaves it.
                if (engine.Weapons.bg_weaponVariantDefs[0] == 0)
                    engine.Weapons.bg_weaponVariantDefs[0] = rig.Game.Database.Find(XAssetType.Weapon, "none")?.Header ?? 0;
                engine.CgameEntityNextWeapon = entity => entity == 77 ? weapon : null;
                // The centity keeps the weapon of an entity that left the snapshot (entity 78); entity 79 was never used.
                engine.CgameEntityRetainedWeapon = entity => entity is 77 or 78 ? weapon : 0;
                Hint(7, -1, 77);
                cg.time = 7000;
                int withEntity = Draw();
                var materials = sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).Select(c => c.Material).Distinct().Count();
                rig.Check(withEntity >= 2 && materials >= 2, $"the weapon hint draws its use string and the hud icon ({withEntity} quad commands, {materials} materials)");
                Hint(7, -1, 78, (byte)weapon);
                rig.Check(Draw() >= 1, "an entity outside the snapshot falls back to playerState.cursorHintWeapon for the icon");
                int retained = sink.Count(LuiRenderCommandKind.DrawUIQuads);
                Hint(7, -1, 79, (byte)weapon);
                rig.Check(Draw() >= 1 && retained >= 1, "the use string reads the centity's retained weapon (CG_GetWeaponUseString), weapon 0 for a centity never used");
            }
            finally { savedDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0); engine.HudWeaponQueries = savedQueries; }
        }
        finally
        {
            engine.cgArray = savedCg; engine.CgameEntityNextWeapon = savedWeapon; engine.CgameEntityRetainedWeapon = savedRetained;
            engine.Weapons.bg_weaponVariantDefs[0] = savedWeapon0;
        }
    }
}
