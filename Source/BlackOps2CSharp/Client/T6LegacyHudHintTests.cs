using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

// Owner draws 330, 113, 80, 90 and 123 of the legacy HUD menus (GHudOwnerDrawHints.cs, GHudOwnerDrawLowAmmo.cs) and the
// wrapped text they draw with (GHudDrawWrappedText.cs).
internal static class T6LegacyHudHintTests
{
    // A 1280 x 720 placement (the rig's own has no viewport): positions come out in real pixels.
    static LuiCodScreenPlacement Placement() => new()
    {
        scaleVirtualToReal = new(2, 1.5f), scaleVirtualToFull = new(2, 1.5f), scaleRealToVirtual = new(.5f, 2f / 3),
        realViewportBase = new(0, 0), realViewportSize = new(1280, 720), realViewableMin = new(64, 36),
        realViewableMax = new(1216, 684), realTweakableMin = new(32, 18), realTweakableMax = new(1248, 702),
        subScreen = new(160, 0), hudSplitscreenScale = 1,
    };

    static LuiRecordedCommand[] Quads(LuiRenderRecordingSink sink) =>
        sink.Commands.Where(c => c.Kind == LuiRenderCommandKind.DrawUIQuads).ToArray();

    // ---- 330: CG_DrawPlayerDirectionalHitIndicator (t6mp 007ad3c0) and CG_DirectionalHitIndicator (007a3740) ----
    [HudSuite("legacy-hud-hitindicator")]
    static void HitIndicator(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        try
        {
            var cg = engine.cgArray = new LuiCodCgame { time = 10000 };
            cg.snap = new LuiCodSnapshot { serverTime = 9950 };
            var rect = new LuiCodHudDraw.Rect(-128, -128, 256, 256, 2, 2);
            uint material = engine.Assets!.RegisterMaterial("white").Header;
            LuiRecordedCommand[] Draw()
            {
                sink.Clear();
                draw.CG_DrawPlayerDirectionalHitIndicator(0, rect, material, Vector4.One);
                return Quads(sink);
            }
            rig.Check(Draw().Length == 0, "no indicator: nothing is drawn");

            // The event: clients 3 and 5 hit the player. Client 3 stands east (+x), client 5 north (+y).
            cg.clientEntities[3].poseOrigin = new(500, 0, 77);
            cg.clientEntities[5].poseOrigin = new(0, 500, 12);
            cg.CG_DirectionalHitIndicator(1u << 3 | 1u << 5, 0);
            rig.Check(cg.directionalHitIndicator[0].time == 9950 && cg.directionalHitIndicator[0].entOrigin == new Vector3(500, 0, 0),
                "the first client of the mask takes slot 0 with the snapshot's server time and its origin, z cleared");
            rig.Check(cg.directionalHitIndicator[1].time == 9950 && cg.directionalHitIndicator[1].entOrigin == new Vector3(0, 500, 0),
                "the second takes the next oldest slot (1: the compare chain prefers the lowest of the equal times above 0)");
            rig.Check(cg.directionalHitIndicator[2].time == 0 && cg.directionalHitIndicator[3].time == 0, "the other slots stay empty");

            // The view looks east: the attacker to the east is straight ahead (angle 0: the texture is not turned).
            cg.directionalHitIndicator[1].time = 0;
            var east = Draw();
            rig.Check(east.Length == 1 && east[0].QuadCount == 1, "one indicator draws one quad");
            if (east.Length == 1)
            {
                float[] st = east[0].St!;
                // Backend vertices 0, 1, 3, 2: with angle 0 the corners are (0,0) (1,0) (0,1) (1,1).
                rig.Check(MathF.Abs(st[0]) < 1e-6f && MathF.Abs(st[1]) < 1e-6f && MathF.Abs(st[2] - 1) < 1e-6f && MathF.Abs(st[3]) < 1e-6f &&
                    MathF.Abs(st[4]) < 1e-6f && MathF.Abs(st[5] - 1) < 1e-6f && MathF.Abs(st[6] - 1) < 1e-6f && MathF.Abs(st[7] - 1) < 1e-6f,
                    $"an attacker straight ahead leaves the texture unturned ({string.Join(", ", st)})");
                // Alpha 1 - (10000 - 9950) / 1000 = 0.95.
                rig.Check(east[0].Colors![0] >> 24 == (uint)(0.95f * 255.0f + 0.5f), $"the alpha falls with the indicator's age ({east[0].Colors![0]:x8})");
            }
            // The view turned north: the same attacker is now 90 degrees to the right, the texture turns a quarter.
            cg.refdefViewaxis[0] = 0; cg.refdefViewaxis[1] = 1;
            var north = Draw();
            rig.Check(north.Length == 1, "still one quad");
            if (north.Length == 1)
            {
                float[] st = north[0].St!;
                rig.Check(MathF.Abs(st[0] - st[4]) > 0.5f || MathF.Abs(st[1] - st[3]) > 0.5f,
                    $"a quarter turn moves the texture corners ({string.Join(", ", st)})");
                // angle = -((90 / 360) - floor(0.25 + 0.5)) * 360 = -90 -> AngleNormalize360 = 270: corner 0 is (0, 1).
                rig.Check(MathF.Abs(st[0] - 0) < 1e-5f && MathF.Abs(st[1] - 1) < 1e-5f, $"corner 0 reads the texture's lower left ({st[0]}, {st[1]})");
            }
            cg.time = 10950;
            rig.Check(Draw().Length == 0, "an indicator a second old (server time 9950, cg.time 10950) is not drawn");

            // The oldest slot is replaced.
            cg.directionalHitIndicator[0].time = 400; cg.directionalHitIndicator[1].time = 300;
            cg.directionalHitIndicator[2].time = 200; cg.directionalHitIndicator[3].time = 100;
            cg.CG_DirectionalHitIndicator(1u << 5, 0);
            rig.Check(cg.directionalHitIndicator[3].time == 9950 && cg.directionalHitIndicator[2].time == 200, "a new hit replaces the oldest slot");
            cg.ClearDirectionalHitIndicatorsAfter(350);
            rig.Check(cg.directionalHitIndicator[0].time == 0 && cg.directionalHitIndicator[1].time == 300 && cg.directionalHitIndicator[3].time == 0,
                "00521190 clears the indicators later than the given time");
        }
        finally { engine.cgArray = savedCg; }
    }

    // ---- 113: CG_DrawInvalidCmdHint (t6mp 007afa50) with CG_SetInvalidCmdHint / CG_SetInvalidStanceHint ----
    [HudSuite("legacy-hud-invalidcmd")]
    static void InvalidCmdHint(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        try
        {
            var cg = engine.cgArray = new LuiCodCgame { time = 20000 };
            cg.predictedPlayerState.image = new byte[GL.playerState_s.Size];
            var rect = new LuiCodHudDraw.Rect(0, 100, 0, 0, 7, 5);
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
            LuiRecordedCommand[] Draw()
            {
                sink.Clear();
                draw.CG_DrawInvalidCmdHint(0, rect, font, 0.35f, Vector4.One, 3);
                return Quads(sink);
            }
            rig.Check(Draw().Length == 0, "no hint: nothing is drawn");
            cg.CG_SetInvalidCmdHint(2);
            rig.Check(cg.invalidCmdHintType == 2 && cg.invalidCmdHintTime == 20000, "007a3f30 latches the type and the time");
            cg.time = 20300;
            cg.CG_SetInvalidCmdHint(2);
            rig.Check(cg.invalidCmdHintTime == 20000, "the same type again does not restart the hint");
            var half = Draw();
            rig.Check(half.Length > 0, "the hint's text is drawn");
            // Alpha (300 % 600) / 600 = 0.5.
            if (half.Length > 0)
                rig.Check(half[^1].Colors![0] >> 24 is 127 or 128, $"the alpha is the 600 ms saw tooth ({half[^1].Colors![0]:x8})");
            cg.time = 20600;
            rig.Check(Draw().All(c => c.Colors!.All(color => color >> 24 == 0)), "at each 600 ms the alpha is back at 0");
            cg.time = 21801;
            rig.Check(Draw().Length == 0 && cg.invalidCmdHintType == 0, "1800 ms after it was set the hint is cleared");

            cg.time = 30000;
            cg.CG_SetInvalidStanceHint(1);
            rig.Check(cg.invalidCmdHintType == 6, "the stand hint (1) is the stand-blocked type 6");
            cg.CG_SetInvalidStanceHint(2);
            rig.Check(cg.invalidCmdHintType == 7, "the crouch hint (2) is 7");
            cg.CG_SetInvalidStanceHint(3);
            rig.Check(cg.invalidCmdHintType == 8, "the prone hint (3) is 8");
            cg.CG_SetInvalidStanceHint(4);
            rig.Check(cg.invalidCmdHintType == 8, "another stance value changes nothing");
            cg.time = 30300;
            // The client registry of the rig is empty: weapon 0 is the default weapon, as BG_ClearWeaponDef (00707820) leaves it.
            uint savedWeapon0 = engine.Weapons.bg_weaponVariantDefs[0];
            try
            {
                if (savedWeapon0 == 0)
                    engine.Weapons.bg_weaponVariantDefs[0] = rig.Game.Database.Find(XAssetType.Weapon, "none")?.Header ?? 0;
                rig.Check(Draw().Length > 0, "the prone-blocked text draws (the weapon decides between its two strings)");
            }
            finally { engine.Weapons.bg_weaponVariantDefs[0] = savedWeapon0; }
            foreach (int silent in new[] { 4, 10 })
            {
                cg.invalidCmdHintType = silent; cg.invalidCmdHintTime = 30000;
                rig.Check(Draw().Length == 0, $"type {silent} has no text");
            }
            cg.invalidCmdHintType = 12; cg.invalidCmdHintTime = 30000;
            rig.Check(Draw().Length > 0, "a turret that cannot be placed says so in multiplayer");
        }
        finally { engine.cgArray = savedCg; }
    }

    // ---- 80: CG_DrawMantleHint (t6mp 007af5d0) ----
    [HudSuite("legacy-hud-mantlehint")]
    static void MantleHint(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var savedPlacement = draw.scrPlaceView[0];
        draw.scrPlaceView[0] = Placement();
        try
        {
            rig.Check(LuiCodHudDraw.MantleFlagsOffset == GL.playerState_s.mantleState + GL.MantleState.flags,
                "the mantle flags offset the plugin reads is the layout's");
            var cg = engine.cgArray = new LuiCodCgame { time = 1000 };
            byte[] ps = cg.predictedPlayerState.image = new byte[GL.playerState_s.Size];
            void Flags(uint flags) => BinaryPrimitives.WriteUInt32LittleEndian(ps.AsSpan(LuiCodHudDraw.MantleFlagsOffset), flags);
            var rect = new LuiCodHudDraw.Rect(0, 115, 40, 40, 7, 5);
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
            uint icon = Lui.LUI_Material_RegisterHandle_desc("hint_mantle"u8);
            LuiRecordedCommand[] Draw()
            {
                sink.Clear();
                draw.CG_DrawMantleHint(0, rect, font, 0.35f, 3);
                return Quads(sink);
            }
            Flags(0x1);
            rig.Check(Draw().Length == 0, "without the hint flags (0x890) nothing is drawn");
            Flags(0x10);
            var mantle = Draw();
            rig.Check(mantle.Length >= 2 && mantle.Any(c => c.Material == icon), "the mantle hint draws its text and the hint_mantle icon");
            float iconTop = mantle.Where(c => c.Material == icon).Select(c => c.Xyz![1]).DefaultIfEmpty().First();
            Flags(0x90);
            var both = Draw();
            rig.Check(both.Length > mantle.Length, "with the mount flag too, the mount text is drawn as well");
            float liftedTop = both.Where(c => c.Material == icon).Select(c => c.Xyz![1]).DefaultIfEmpty().First();
            rig.Check(iconTop - liftedTop == 35, $"the mantle hint moves up 35 units (vertical alignment 5 is unscaled) when the mount hint shows ({iconTop} -> {liftedTop})");
            Flags(0x800);
            var hatch = Draw();
            rig.Check(hatch.Length > 0 && hatch.All(c => c.Material != icon), "the hatch hint is text only");
            Flags(0x80);
            var mount = Draw();
            rig.Check(mount.Length > 0 && mount.All(c => c.Material != icon), "the mount hint alone is text only");
        }
        finally { engine.cgArray = savedCg; draw.scrPlaceView[0] = savedPlacement; }
    }

    // ---- 90: CG_DrawCenterString (t6mp 005953a0) and CG_FadeColor (0040a5c0) ----
    [HudSuite("legacy-hud-centerstring")]
    static void CenterString(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        try
        {
            rig.Check(LuiCodHudDraw.CG_FadeColor(1000, 0, 500, 100) is null, "no start time: no colour");
            rig.Check(LuiCodHudDraw.CG_FadeColor(1500, 1000, 500, 100) is null, "the total has passed: no colour");
            rig.Check(LuiCodHudDraw.CG_FadeColor(1200, 1000, 500, 100) == Vector4.One, "before the fade: opaque white");
            rig.Check(LuiCodHudDraw.CG_FadeColor(1450, 1000, 500, 100) == new Vector4(1, 1, 1, 0.5f), "half of the fade left: alpha 0.5");

            var cg = engine.cgArray = new LuiCodCgame { time = 50000 };
            var rect = new LuiCodHudDraw.Rect(0, 120, 0, 0, 7, 5);
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.4f);
            int Draw()
            {
                sink.Clear();
                draw.CG_DrawCenterString(0, rect, font, 0.4f, Vector4.One, 3);
                return Quads(sink).Length;
            }
            draw.centerPrintTime = 0;
            rig.Check(Draw() == 0, "t6mp never sets a centre print time: nothing is drawn");
            // The state as a writer would leave it (the client image has none).
            draw.centerPrintText = "Centre"u8.ToArray(); draw.centerPrintTime = 50000; draw.centerPrintPriority = 1;
            cg.time = 51000;
            rig.Check(Draw() > 0, "a centre print within cg_centertime draws its text");
            float seconds = Dvars.Dvar_GetFloat(Dvars.Current.Dvar_FindVar("cg_centertime"u8));
            cg.time = 50000 + (int)(seconds * 1000);
            rig.Check(Draw() == 0 && draw.centerPrintTime == 0 && draw.centerPrintPriority == 0,
                "after cg_centertime the print and its priority are cleared");
            draw.centerPrintTime = 60000; cg.time = 59000;
            rig.Check(Draw() == 0 && draw.centerPrintTime == 0, "a print from the future (a time jump back) is dropped");
        }
        finally { engine.cgArray = savedCg; draw.centerPrintTime = 0; draw.centerPrintPriority = 0; draw.centerPrintText = []; }
    }

    // ---- R_TextLineWrapPosition (t6mp 007334b0) and UI_DrawWrappedText (0044aa20) ----
    [HudSuite("legacy-hud-wrappedtext")]
    static void WrappedText(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
        static byte[] Z(string s) => [.. Encoding.Latin1.GetBytes(s), 0, 0, 0, 0];
        int Wrap(string s, int pixels, int buffer = 0x400) => LuiCodHudDraw.R_TextLineWrapPosition(Z(s), 0, buffer, pixels, font, 1.0f);
        int Width(string s) => Lui.R_TextWidthLocal_desc(0, Encoding.Latin1.GetBytes(s), 0, font);

        rig.Check(Wrap("alpha beta", 100000) == 10, "a line that fits ends at the terminator");
        rig.Check(Wrap("alpha\nbeta", 100000) == 6, "a line feed ends the line after it");
        int alpha = Width("alpha "), both = Width("alpha beta");
        rig.Check(Wrap("alpha beta gamma", alpha + (both - alpha) / 2) == 6, "an overflow breaks after the last space that fitted");
        rig.Check(Wrap("alphabetagamma", Width("alph")) is 4 or 5, "without a break the line ends at the character that overflowed");
        rig.Check(Wrap("^1alpha", 100000) == 7, "a colour code takes no width");
        rig.Check(Wrap("", 100) == 0, "an empty text ends where it starts");
        rig.Check(Wrap("abcdef", 100000, 3) == 3, "a line of the buffer's size ends at its last character when there is no break");

        var p = draw.scrPlaceView[0];
        var rect = new LuiCodHudDraw.Rect(0, 0, 100000, 20, 7, 5);
        LuiCodHudDraw.Rect Draw(string s, LuiCodHudDraw.Rect r, int align)
        {
            sink.Clear();
            return draw.UI_DrawWrappedText(0, p, Encoding.Latin1.GetBytes(s), r, font, 10, 50, 0.35f, Vector4.One, 0, align);
        }
        var one = Draw("alpha beta", rect, 0);
        rig.Check(Quads(sink).Length > 0 && one.X == 10 && one.Y == 50 && one.W > 0 && one.H > 0, "one line: the text rect is the line");
        var two = Draw("alpha\nbeta", rect, 0);
        rig.Check(two.H == one.H * 2, $"two lines are two line heights ({one.H} -> {two.H})");
        var narrow = new LuiCodHudDraw.Rect(0, 0, one.W * 0.75f, 20, 7, 5);
        var wrapped = Draw("alpha beta", narrow, 0);
        rig.Check(wrapped.H == one.H * 2 && wrapped.W < one.W, "a rect narrower than the text wraps it at the space");
        var centred = Draw("alpha beta", narrow, 1);
        rig.Check(centred.H == one.H * 2, "a centred text wider than its rect is wrapped into balanced lines");
        var right = Draw("alpha", rect, 2);
        rig.Check(right.X == 10 + rect.W - right.W, "right alignment ends each line at x + the rect's width");
        var bottom = Draw("alpha", rect, 12);
        rig.Check(bottom.Y == 50 && bottom.H == 20 + one.H, "vertical mode 12 starts the text a rect height lower");
    }

    // ---- 123: CG_DrawPlayerWeaponLowAmmoWarning (t6mp 005eaee0) ----
    [HudSuite("legacy-hud-lowammo")]
    static void LowAmmo(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var draw = engine.hudDraw;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var savedDefs = (uint[])engine.Weapons.bg_weaponVariantDefs.Clone();
        int savedCount = engine.Weapons.bg_numWeapons;
        var savedQueries = engine.HudWeaponQueries;
        try
        {
            Dvars.Current.CG_RegisterHudDvars_desc();
            var z = rig.Game.Database.Memory;
            uint weapon = 0, def = 0;
            foreach (string name in new[] { "an94_mp", "m16_mp", "tar21_mp", "scar_mp" })
            {
                uint candidate = rig.Game.G_GetWeaponForFullName(name);
                if (candidate == 0 || weapon != 0) continue;
                uint d = z.U32(rig.Game.WeaponRegistry.bg_weaponVariantDefs[candidate & 0xff] + L.WeaponVariantDef.weapDef);
                if (z.I32(d + L.WeaponDef.ammoCounterClip) != 0 && z.U8(d + L.WeaponDef.unlimitedAmmo) == 0 &&
                    z.U8(d + L.WeaponDef.bNoPartialReload) == 0 && z.U8(d + L.WeaponDef.bClipOnly) == 0 &&
                    z.F32(d + L.WeaponDef.lowAmmoWarningThreshold) > 0)
                { weapon = candidate; def = d; }
            }
            rig.Check(weapon != 0, "the server registry has a magazine-fed rifle with a low ammo threshold");
            if (weapon == 0) return;
            engine.HudWeaponQueries = new T6HudWeaponQueries(rig.Game.WeaponDefs, rig.Game.LiveWeaponDvars.Values);
            rig.Game.WeaponRegistry.bg_weaponVariantDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0);
            engine.Weapons.bg_numWeapons = rig.Game.WeaponRegistry.bg_numWeapons;
            if (engine.Weapons.bg_weaponVariantDefs[0] == 0)
                engine.Weapons.bg_weaponVariantDefs[0] = rig.Game.Database.Find(XAssetType.Weapon, "none")?.Header ?? 0;
            int clipSize = engine.HudWeaponQueries.ClipSize(weapon);
            float threshold = z.F32(def + L.WeaponDef.lowAmmoWarningThreshold);
            int low = (int)(clipSize * threshold);
            rig.Check(clipSize > 1 && low >= 1, $"clip {clipSize}, threshold {threshold}: {low} rounds or fewer warn");

            var cg = engine.cgArray = new LuiCodCgame { time = 40000 };
            var ps = cg.predictedPlayerState;
            ps.image = new byte[GL.playerState_s.Size];
            ps.weapon = weapon; ps.heldWeapons[0] = weapon;
            void Ammo(int clip, int reserve) { ps.ammoInClip[0] = clip; ps.ammoNotInClip[0] = reserve; }
            var rect = new LuiCodHudDraw.Rect(-100, 60, 200, 20, 7, 5);
            uint font = draw.UI_GetFontHandle(draw.scrPlaceView[0], 4, 0.35f);
            (int Count, uint Color) Draw(uint material = 0)
            {
                sink.Clear();
                draw.CG_DrawPlayerWeaponLowAmmoWarning(0, rect, font, 0.35f, 3, 0, 0, 1, material);
                var quads = Quads(sink);
                return (quads.Length, quads.Length == 0 ? 0 : quads[^1].Colors![^1]);
            }
            Ammo(clipSize, 90);
            rig.Check(draw.CG_CheckForLowClip(ps, weapon) == false && Draw().Count == 0, "a full clip does not warn");
            Ammo(low, 90);
            var reload = Draw();
            rig.Check(draw.CG_CheckForLowClip(ps, weapon) && reload.Count > 0, "a low clip with ammo in reserve draws the reload hint");
            Ammo(low, 0);
            var lowNoReload = Draw();
            rig.Check(lowNoReload.Count > 0 && (lowNoReload.Color & 0xffffff) != (reload.Color & 0xffffff),
                $"a low clip without reserve draws the low ammo warning in its own colours ({reload.Color:x8} / {lowNoReload.Color:x8})");
            Ammo(0, 0);
            var none = Draw();
            rig.Check(none.Count > 0 && (none.Color & 0xffffff) != (lowNoReload.Color & 0xffffff), "an empty weapon draws the no ammo warning");
            uint background = engine.Assets!.RegisterMaterial("white").Header;
            rig.Check(Draw(background).Count > none.Count, "with a background material the rect is drawn behind the text");

            // The gates.
            Ammo(low, 90);
            foreach (int state in new[] { 0xb, 0xc, 0xd, 0xe, 0xf, 0x10, 0x11, 0x12 })
            {
                ps.weaponstate = state;
                rig.Check(Draw().Count == 0, $"weapon state {state:x} (a reload) draws no warning");
            }
            ps.weaponstate = 0;
            ps.pm_type = 10;
            rig.Check(Draw().Count == 0, "a dead player (pm_type 10) draws no warning");
            ps.pm_type = 5;
            rig.Check(Draw().Count == 0, "pm_type 5 draws no warning");
            ps.pm_type = 0;
            ps.eFlags = 0x100;
            rig.Check(Draw().Count == 0, "eFlags 0x300 (a turret) draws no warning");
            ps.eFlags = 0;
            ps.weapFlags = 0x80;
            rig.Check(Draw().Count == 0, "weapFlags 0x80 hides the ammo counter and the warning");
            ps.weapFlags = 0;
            BinaryPrimitives.WriteInt32LittleEndian(ps.image.AsSpan(GL.playerState_s.waterlevel), 4);
            rig.Check(Draw().Count == 0, "under water (waterlevel 4) draws no warning");
            BinaryPrimitives.WriteInt32LittleEndian(ps.image.AsSpan(GL.playerState_s.waterlevel), 0);
            cg.drawHud = 0;
            rig.Check(Draw().Count == 0, "without cg.drawHud the ammo counter fade is 0");
            cg.drawHud = 1;
            rig.Check(Draw().Count > 0, "and the warning is back");
            ps.weapon = 0;
            rig.Check(Draw().Count == 0, "no weapon: no warning");
        }
        finally
        {
            engine.cgArray = savedCg; engine.HudWeaponQueries = savedQueries;
            savedDefs.CopyTo(engine.Weapons.bg_weaponVariantDefs, 0); engine.Weapons.bg_numWeapons = savedCount;
        }
    }
}
