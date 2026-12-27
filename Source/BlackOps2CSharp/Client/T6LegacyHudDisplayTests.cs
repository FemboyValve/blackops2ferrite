using T6.Content;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using L = T6.Content.Loader.L;

namespace T6.Game;

// The legacy MenuDef HUD display context (cgDC, LegacyUiDisplayContext) over the zone's own HUD menu lists.
internal static class T6LegacyHudDisplayTests
{
    // Every owner-draw id an item of a ui_mp/hud*.txt menu list carries, from the zone.
    static SortedSet<int> ZoneOwnerDraws(T6HudRig rig)
    {
        var db = rig.Game.Database; var z = db.Memory;
        var ids = new SortedSet<int>();
        foreach (var list in db.AssetsOfType(XAssetType.MenuList).Where(list => list.Name.StartsWith("ui_mp/hud", StringComparison.Ordinal)))
        {
            int count = z.I32(list.Header + L.MenuList.menuCount);
            uint menus = z.U32(list.Header + L.MenuList.menus);
            for (int i = 0; i < count; ++i)
            {
                uint menu = z.U32(menus + (uint)i * 4);
                int items = z.I32(menu + L.menuDef_t.itemCount);
                uint array = z.U32(menu + L.menuDef_t.items);
                for (int n = 0; n < items; ++n)
                {
                    uint item = z.U32(array + (uint)n * 4);
                    if (z.I32(item + L.itemDef_s.type) is 6 or 0x12 or 0x14)
                        ids.Add(z.I32(item + L.windowDef_t.ownerDraw));
                }
            }
        }
        return ids;
    }

    // The list of Docs/T6MpPortBacklog.md cannot drift: it is the zone's.
    // UI_DrawPlayerEmblemServerLUI (t6mp 0048eca0): the killcam's attacker emblem. An xuid of 0 has no emblem (00535eb9).
    [HudSuite("lui-emblem-server")]
    static void EmblemServer(T6HudRig rig)
    {
        var cg = new LuiCodCgame();
        var sink = (T6.Content.Lui.LuiRenderRecordingSink)T6.Content.Lui.Lui.RenderSink;
        sink.Clear();
        T6.Content.Lui.Lui.UI_DrawPlayerEmblemServerLUI(cg, 3);
        rig.Check(sink.Commands.Count == 0, "a client without an xuid (a bot, an offline player) draws no emblem and does not trap");
        cg.clientinfo[3].xuid = 0x0110000100000001;
        uint trap = 0;
        try { T6.Content.Lui.Lui.UI_DrawPlayerEmblemServerLUI(cg, 3); } catch (T6.Content.Hks.HksTrapException e) { trap = e.Address; }
        rig.Check(trap == 0x0069d3b0, $"a real xuid reaches the emblem cache: a trap that names it ({trap:x8})");
    }

    [HudSuite("legacy-hud-ownerdraws")]
    static void OwnerDraws(T6HudRig rig)
    {
        var zone = ZoneOwnerDraws(rig);
        var table = new SortedSet<int>(LegacyUiDisplayContext.HudOwnerDraws.Keys);
        rig.Check(zone.Count != 0, "the zone's HUD menu lists carry owner-draw items");
        rig.Check(zone.SetEquals(table), "LegacyUiDisplayContext.HudOwnerDraws lists exactly the owner-draw ids of the zone's HUD menus " +
            $"(zone only: [{string.Join(", ", zone.Except(table))}]; table only: [{string.Join(", ", table.Except(zone))}])");
        rig.Check(LegacyUiDisplayContext.PortedOwnerDraws.Keys.All(table.Contains), "every ported owner draw is one of the listed ids");
        int ported = 0;
        foreach (int id in table)
        {
            var (function, address) = LegacyUiDisplayContext.HudOwnerDraws[id];
            bool done = LegacyUiDisplayContext.PortedOwnerDraws.ContainsKey(id);
            if (done) ++ported;
            Console.WriteLine($"owner draw {id,3}: {function} {(address == 0 ? "" : $"(server {address:x8}) ")}{(done ? "ported" : "NOT PORTED")}");
        }
        Console.WriteLine($"owner draws: {ported} of {table.Count} ported");
    }

    // The display context traps on what it does not port (window styles, borders, rotation, UI3D, sounds, item types,
    // script commands). None of that is reachable from the zone's HUD menus: this suite proves it from the zone.
    [HudSuite("legacy-hud-zone-shape")]
    static void ZoneShape(T6HudRig rig)
    {
        var db = rig.Game.Database; var z = db.Memory;
        string S(uint p) => p == 0 ? "" : z.CString(p);
        var problems = new List<string>();
        var commands = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        int menuCount = 0, itemCount = 0, stateCount = 0;
        foreach (var list in db.AssetsOfType(XAssetType.MenuList).Where(list => list.Name.StartsWith("ui_mp/hud", StringComparison.Ordinal)))
        {
            int count = z.I32(list.Header + L.MenuList.menuCount);
            uint menus = z.U32(list.Header + L.MenuList.menus);
            for (int i = 0; i < count; ++i)
            {
                uint menu = z.U32(menus + (uint)i * 4);
                string menuName = S(z.U32(menu));
                ++menuCount;
                if (z.U8(menu + L.windowDef_t.style) != 0 || z.U8(menu + L.windowDef_t.border) != 0) problems.Add($"{menuName}: menu window style / border");
                if (z.I32(menu + L.menuDef_t.ui3dWindowId) >= 0) problems.Add($"{menuName}: UI3D window");
                if (z.U32(menu + L.menuDef_t.soundName) != 0) problems.Add($"{menuName}: sound");
                if ((z.U32(menu + L.windowDef_t.staticFlags) & 0x30000000) != 0) problems.Add($"{menuName}: scope / flash visibility flags");
                if ((z.U32(menu + L.windowDef_t.dynamicFlags) & 0xe2000) != 0) problems.Add($"{menuName}: transition flags");
                int items = z.I32(menu + L.menuDef_t.itemCount);
                uint array = z.U32(menu + L.menuDef_t.items);
                for (int n = 0; n < items; ++n)
                {
                    uint item = z.U32(array + (uint)n * 4);
                    string name = $"{menuName}/{S(z.U32(item))}#{n}";
                    ++itemCount;
                    int type = z.I32(item + L.itemDef_s.type);
                    byte style = z.U8(item + L.windowDef_t.style);
                    if (type is not (0 or 1 or 6 or 0x12 or 0x14)) problems.Add($"{name}: item type {type}");
                    if (style is not (0 or 3)) problems.Add($"{name}: window style {style}");
                    if (z.U8(item + L.windowDef_t.border) != 0) problems.Add($"{name}: border");
                    if (z.F32(item + L.windowDef_t.rotation) != 0) problems.Add($"{name}: rotation");
                    if (z.U32(item + L.itemDef_s.parent) != menu) problems.Add($"{name}: parent is not its menu");
                    if ((z.U32(item + L.windowDef_t.dynamicFlags) & 2) != 0) problems.Add($"{name}: focus flag");
                    uint animation = z.U32(item + L.itemDef_s.animInfo);
                    if (animation == 0) continue;
                    int states = z.I32(animation + L.UIAnimInfo.animStateCount);
                    uint stateArray = z.U32(animation + L.UIAnimInfo.animStates);
                    for (int s = 0; s < states; ++s)
                    {
                        uint state = z.U32(stateArray + (uint)s * 4);
                        ++stateCount;
                        if (z.F32(state + L.animParamsDef_t.rotation) != 0) problems.Add($"{name}: state {S(z.U32(state))} rotates");
                        if (z.F32(state + L.animParamsDef_t.borderSize) != z.F32(item + L.windowDef_t.borderSize)) problems.Add($"{name}: state {S(z.U32(state))} changes the border");
                        for (uint handler = z.U32(state + L.animParamsDef_t.onEvent); handler != 0; handler = z.U32(handler + L.GenericEventHandler.next))
                            for (uint script = z.U32(handler + L.GenericEventHandler.eventScript); script != 0; script = z.U32(script + L.GenericEventScript.next))
                                foreach (string command in S(z.U32(script + L.GenericEventScript.action)).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                                {
                                    string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                                    commands.Add(words[0].Equals("execnow", StringComparison.OrdinalIgnoreCase) && words.Length > 1 ? "execnow " + words[1] : words[0]);
                                }
                    }
                }
            }
        }
        Console.WriteLine($"HUD menu lists: {menuCount} menus, {itemCount} items, {stateCount} animation states; script commands: {string.Join(", ", commands)}");
        foreach (string problem in problems) Console.WriteLine("  " + problem);
        rig.Check(menuCount != 0 && problems.Count == 0, $"no HUD menu or item reaches an unported arm of the display context ({problems.Count} do)");
        rig.Check(commands.SetEquals(["changeState", "execnow ui_animate", "execnow set"]),
            "the HUD state scripts use changeState, execnow ui_animate and execnow set only");
    }

    // The expression functions the HUD menus' statements call, and which of them the port has.
    [HudSuite("legacy-hud-expressions")]
    static void Expressions(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var savedCg = engine.cgArray;
        try
        {
            engine.cgArray = new LuiCodCgame { time = 1000 };
            engine.LoadLegacyHudMenus();
            engine.MountLegacyUiDisplayContexts();
            var users = new SortedDictionary<int, List<string>>();
            foreach (var (menu, item, kind, functions) in engine.LegacyHudDisplay!.ExpressionCensus())
                foreach (int function in functions)
                {
                    if (!users.TryGetValue(function, out var list)) users[function] = list = [];
                    list.Add($"{menu}{(item.Length == 0 ? "" : "/" + item)}.{kind}");
                }
            rig.Check(users.Count != 0 && !users.ContainsKey(-1), "every expression function of the HUD menus maps through expressions/functions.txt");
            int missing = 0;
            foreach (var (function, list) in users)
            {
                bool ported = LuiCodSeam.ExpressionFunctionIsTranscribed(function);
                if (!ported) ++missing;
                string name = (uint)(function - 24) < (uint)LuiCod.g_expFunctionNames.Length
                    ? System.Text.Encoding.Latin1.GetString(LuiCod.g_expFunctionNames[function - 24]) : "?";
                Console.WriteLine($"expression {name} (rpnFunctions[{function}]) {(ported ? "ported" : "NOT PORTED")}: {list.Count} uses, e.g. {string.Join(", ", list.Distinct().Take(3))}");
            }
            Console.WriteLine($"HUD expression functions: {users.Count - missing} of {users.Count} ported");
        }
        finally { engine.ClearLegacyHudMenus(); engine.cgArray = savedCg; }
    }

    [HudSuite("legacy-hud-display")]
    static void Display(T6HudRig rig)
    {
        using var isolation = rig.Isolate();
        var engine = rig.ClientEngine;
        var z = rig.Game.Database.Memory;
        var sink = (LuiRenderRecordingSink)Lui.RenderSink;
        var savedCg = engine.cgArray;
        var printed = new List<string>();
        var savedPrint = engine.Print;
        ulong savedVisibility = engine.visibilityBits[0];
        int savedFlags = engine.clientUIActiveFlags;
        uint savedWeapon0 = engine.Weapons.bg_weaponVariantDefs[0];
        try
        {
            engine.Print = printed.Add;
            var cg = engine.cgArray = new LuiCodCgame { time = 1000 };
            // The owner draws read the snapshot's and the predicted player state and the HUD dvars CG_Init registers.
            cg.nextSnap = new LuiCodSnapshot();
            cg.nextSnap.ps.image = new byte[GL.playerState_s.Size];
            cg.predictedPlayerState.image = new byte[GL.playerState_s.Size];
            Dvars.Current.CG_RegisterHudDvars_desc();
            // The visibility statements read the held weapon's definition. The rig's client registry is empty: weapon 0
            // is the default weapon, as BG_ClearWeaponDef (00707820) leaves it.
            if (engine.Weapons.bg_weaponVariantDefs[0] == 0)
                engine.Weapons.bg_weaponVariantDefs[0] = rig.Game.Database.Find(XAssetType.Weapon, "none")?.Header ?? 0;
            rig.Check(engine.Weapons.bg_weaponVariantDefs[0] != 0, "weapon 0 is the default weapon definition");
            engine.LoadLegacyHudMenus();
            engine.MountLegacyUiDisplayContexts();
            var display = engine.LegacyHudDisplay;
            rig.Check(display is not null && engine.LegacyFrontendDisplay is not null && engine.LegacyHudMenus.Count >= 30,
                $"CG_Init mounts cgDC and uiDC over the registered menus ({engine.LegacyHudMenus.Count} HUD menus)");
            if (display is null) return;
            uint menu = engine.FindLegacyHudMenu("fullscreen_dirt");
            rig.Check(menu != 0 && engine.LegacyHudMenus.Contains(menu), "fullscreen_dirt is a registered HUD menu");
            uint Item(string name)
            {
                int count = z.I32(menu + L.menuDef_t.itemCount); uint items = z.U32(menu + L.menuDef_t.items);
                for (int i = 0; i < count; ++i)
                {
                    uint item = z.U32(items + (uint)i * 4);
                    uint text = z.U32(item);
                    if (text != 0 && z.CString(text) == name) return item;
                }
                throw new InvalidOperationException(name);
            }
            float Alpha(uint item) => z.F32(item + L.windowDef_t.foreColor + 12);
            int Animating(uint item) => z.I32(z.U32(item + L.itemDef_s.animInfo) + L.UIAnimInfo.animating);
            uint dirt = Item("dirt"), blurred = Item("blurred_dirt");

            // The menu is visible to a playing client: no hud visibility bit set, the cgame active.
            engine.visibilityBits[0] = 0;
            engine.clientUIActiveFlags |= 0x20;
            bool visible = display.Menu_IsVisible(0, menu);
            Console.WriteLine($"fullscreen_dirt visible={visible} dirt alpha={Alpha(dirt)}");
            sink.Clear();
            bool painted = display.Menu_Paint(0, menu);
            rig.Check(visible && !painted && sink.Commands.Count == 0,
                "a visible menu whose items are all transparent decorations is not painted");

            // animateui("fullscreen_dirt", "dirt", "in", 100): the script's entry (CScr_AnimateUI -> UI_AnimateItem).
            engine.AnimateLegacyUi(0, "fullscreen_dirt", "dirt", "in", 100);
            rig.Check(Animating(dirt) == 1 && Alpha(dirt) == 0.0f, "animateui starts the item's state animation on the cgDC clock");
            cg.time = 1050;
            sink.Clear();
            rig.Check(display.Menu_Paint(0, menu) && MathF.Abs(Alpha(dirt) - 0.5f) < 1e-4f, "Menu_Paint advances the animation: half way, alpha 0.5");
            rig.Check(sink.Count(LuiRenderCommandKind.DrawUIQuads) == 1, "the item's material window is drawn (one stretch pic)");
            rig.Check((z.U32(dirt + L.windowDef_t.dynamicFlags) & 0x10000) != 0, "the window draws with its authored colour (forecolor set)");
            cg.time = 1100;
            display.Menu_Paint(0, menu);
            rig.Check(Animating(dirt) == 1 && MathF.Abs(Alpha(dirt) - 1.0f) < 1e-4f,
                "at the end the state's onEnter script runs: changeState in_2 195 starts the next animation");
            cg.time = 1295;
            display.Menu_Paint(0, menu);
            rig.Check(MathF.Abs(Alpha(dirt) - 0.25f) < 1e-4f && Animating(dirt) == 1 && Animating(blurred) == 1,
                "in_2's script chains in_3 and runs `execnow ui_animate fullscreen_dirt blurred_dirt in 65` through the command buffer");
            cg.time = 1360;
            display.Menu_Paint(0, menu);
            rig.Check(Alpha(dirt) == 0.0f && Animating(dirt) == 0 && MathF.Abs(Alpha(blurred) - 1.0f) < 1e-4f && Animating(blurred) == 1,
                "in_3 ends the dirt; the blurred dirt is in and waits (changeState wait 2000)");
            cg.time = 1360 + 2000 + 1000;
            display.Menu_Paint(0, menu);       // wait ends -> out 1000 starts
            cg.time += 1000;
            display.Menu_Paint(0, menu);
            rig.Check(Alpha(blurred) == 0.0f && Animating(blurred) == 0, "the blurred dirt fades out and the chain ends");
            sink.Clear();
            rig.Check(!display.Menu_Paint(0, menu) && sink.Commands.Count == 0, "with every item transparent again the menu is not painted");

            // Visibility bits: the menu's hideBits mask.
            ulong hide = z.U32(menu + L.menuDef_t.hideBits) | (ulong)z.U32(menu + L.menuDef_t.hideBits + 4) << 32;
            ulong outside = ~hide & (ulong)-(long)(~hide);           // the lowest bit the mask leaves out
            if (outside != 0)
            {
                engine.visibilityBits[0] = outside;
                rig.Check(!display.Menu_IsVisible(0, menu), "a visibility bit outside the menu's hideBits hides it");
                engine.visibilityBits[0] = 0;
            }

            // The whole context paints without a trap; the unported owner draws are reported once each.
            printed.Clear();
            sink.Clear();
            display.Menu_PaintAll(0);
            display.Menu_PaintAll(0);
            var reports = printed.Where(line => line.Contains("is not ported")).ToList();
            rig.Check(reports.Count == reports.Distinct().Count(), "an unported owner draw is reported once, not every frame");
            foreach (string line in reports) Console.Write("  " + line);
            Console.WriteLine($"Menu_PaintAll: {sink.Count(LuiRenderCommandKind.DrawUIQuads)} quads in two frames, {reports.Count} reports");

            // The per-frame cost of the whole context (33 menus), reported.
            display.Menu_PaintAll(0);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 200; ++i) { sink.Clear(); display.Menu_PaintAll(0); }
            Console.WriteLine($"Menu_PaintAll: {watch.Elapsed.TotalMilliseconds / 200:F3} ms per frame");

            // A menu-script command outside the ported set is a loud trap.
            uint address = 0;
            try { display.Item_RunScript(dirt, "open main ;"); }
            catch (HksTrapException trap) { address = trap.Address; }
            rig.Check(address == 0x006c1480, "an unported menu script command traps at Item_RunScript");

            // Leaving the level retires the contexts and the animations.
            engine.AnimateLegacyUi(0, "fullscreen_dirt", "dirt", "in", 100);
            engine.ClearLegacyHudMenus();
            rig.Check(engine.LegacyHudDisplay is null && Animating(dirt) == 0 && engine.LegacyHudMenus.Count == 0,
                "clearing the HUD menus unmounts the display contexts and stops their animations");
        }
        finally
        {
            engine.ClearLegacyHudMenus();
            engine.Print = savedPrint; engine.cgArray = savedCg;
            engine.visibilityBits[0] = savedVisibility; engine.clientUIActiveFlags = savedFlags;
            engine.Weapons.bg_weaponVariantDefs[0] = savedWeapon0;
        }
    }

    [HudSuite("legacy-hud-scrplace")]
    static void ScrPlace(T6HudRig rig)
    {
        var p = new LuiCodScreenPlacement
        {
            scaleVirtualToReal = new(2, 1.5f), scaleVirtualToFull = new(3, 2.25f), scaleRealToVirtual = new(.5f, 2f / 3),
            realViewportBase = new(10, 20), realViewportSize = new(1280, 720), realViewableMin = new(64, 36),
            realViewableMax = new(1216, 684), realTweakableMin = new(32, 18), realTweakableMax = new(1248, 702),
            subScreen = new(160, 0), hudSplitscreenScale = 1,
        };
        (float X, float Y, float W, float H) Apply(int horz, int vert)
        {
            float x = 10, y = 20, w = 100, h = 50;
            LegacyUiDisplayContext.ScrPlace_ApplyRect(p, ref x, ref y, ref w, ref h, horz, vert);
            return (x, y, w, h);
        }
        rig.CheckEqual(Apply(0, 0), (180f, 30f, 200f, 75f), "sub-screen alignment");
        rig.CheckEqual(Apply(1, 1), (84f, 66f, 200f, 75f), "viewable minimum");
        rig.CheckEqual(Apply(2, 2), (670f, 410f, 200f, 75f), "viewport centre");
        rig.CheckEqual(Apply(3, 3), (1236f, 714f, 200f, 75f), "viewable maximum");
        rig.CheckEqual(Apply(4, 4), (130f, 445f, 300f, 112.5f), "fullscreen: (base + scale) * x as retail computes it");
        rig.CheckEqual(Apply(5, 5), (10f, 20f, 100f, 50f), "no alignment");
        rig.CheckEqual(Apply(7, 7), (660f, 390f, 200f, 75f), "viewable centre");
        rig.CheckEqual(Apply(9, 9), (660f, 390f, 200f, 75f), "tweakable centre");
        rig.CheckEqual(Apply(8, 10), (52f, 732f, 200f, 75f), "tweakable minimum / maximum");
    }
}
