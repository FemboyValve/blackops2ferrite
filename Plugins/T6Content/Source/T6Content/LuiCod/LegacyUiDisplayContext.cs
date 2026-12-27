using System.Numerics;
using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

// ============================================================================
// The legacy MenuDef display context (UiContext): cgDC[localClientNum], the HUD's, and uiInfoArray[0].uiDC, the front
// end's. It is the production ILegacyUiAnimationContext: the item animations (LegacyUiAnimationOwner) read its clock,
// its expression interpreter and its event scripts, and the context paints its registered menus.
//
//   server 006d0d70  Menu_PaintAll      every registered menu that is not on the open stack
//   server 006d0710  Menu_Paint         visibility, item animation, position, window, items
//   server 006cfaa0  Menu_IsVisible     server 006d89d0  Item_IsVisible     server 006d8a80  Item_EnableShowViaDvar
//   server 006cf170  Item_Paint         server 006bb630  Window_Paint       server 006ce730  Item_OwnerDraw_Paint
//   server 006c1480  Item_RunScript     server 006c00d0  Script_ChangeState server 006c0660  Script_ExecNow
//   server 006a3cd0  UI_DrawHandlePic   server 0050fce0  ScrPlace_ApplyRect
//
// cgDC is painted by CG_Draw2DInternal (server 0042b280) right after CG_Draw2dHudElems; uiDC by UI_Refresh (server
// 006b06a0). No legacy menu opener is ported, so the open-menu stack is empty: Menu_PaintAll's second half (the stack,
// the blur focus, the toast popup) has nothing to paint.
//
// What the HUD menu lists (ui_mp/hud*.txt) do not use is a loud trap at its retail address rather than a guess: the
// window styles other than 0 and 3, borders, rotated windows, UI3D windows, open / close transitions, menu sounds,
// focus, the menu-script commands other than changeState and execnow, and the item types other than plain windows,
// text and owner draws.
//
// Interim state (Docs/T6MpPortBacklog.md lists every id): an owner-draw id without a ported draw function, and
// Item_Text_Paint (server 006ca5d0), are reported once and draw nothing.
// ============================================================================
internal sealed class LegacyUiDisplayContext : ILegacyUiAnimationContext
{
    /// <summary>What UI_OwnerDraw / UI_OwnerDrawText hand a CG_OwnerDraw / CG_OwnerDrawText case: the item's rectangle,
    /// the draw colour, and for the text owner draws the font, the text scale, style and alignment.</summary>
    internal readonly record struct OwnerDrawArgs(LuiCodHudDraw.Rect Rect, LuiCodHudDraw.Rect ParentRect, Vector4 Color, uint Material,
        uint Font, float Scale, int TextStyle, float TextAlignX, float TextAlignY, int TextAlignMode);

    /// <summary>A CG_OwnerDraw / CG_OwnerDrawText case.</summary>
    internal delegate void OwnerDraw(LegacyUiDisplayContext context, int localClientNum, uint item, in OwnerDrawArgs args);

    /// <summary>Every owner-draw id the HUD menu lists use (CG_OwnerDraw server 00467480, CG_OwnerDrawText server
    /// 00467c70), with the retail function it dispatches to. Address 0: the dispatchers have no case for the id and
    /// retail draws nothing.</summary>
    internal static readonly IReadOnlyDictionary<int, (string Function, uint Address)> HudOwnerDraws =
        new Dictionary<int, (string, uint)>
        {
            [7] = ("CG_DrawPlayerHeatValue", 0x0045b150), [11] = ("CG_DrawPlayerFuelAmmoValue", 0x0045b4a0),
            [20] = ("CG_DrawPlayerStance", 0x0045be70), [71] = ("CG_DrawHoldBreathHint", 0x0045e390),
            [72] = ("CG_DrawCursorhint", 0x0045d8f0), [80] = ("CG_DrawMantleHint", 0x0045f5f0),
            [90] = ("CG_DrawCenterString", 0x004294c0), [97] = ("(no case)", 0),
            [112] = ("CG_DrawPlayerLowHealthOverlay", 0x0045cfd0), [113] = ("CG_DrawInvalidCmdHint", 0x0045fc00),
            [123] = ("CG_DrawPlayerWeaponLowAmmoWarning", 0x00415800), [130] = ("CG_DrawFuelTankPercentage", 0x004137b0),
            [311] = ("CG_DrawHoldBreathZoomHint", 0x0045e5a0), [330] = ("CG_DrawPlayerDirectionalHitIndicator", 0x0045d190),
            [335] = ("CG_DrawTargetHighlights", 0x00466ef0),
            [364] = ("CG_DrawRemoteMissileBoostHint + CG_DrawGuidedMissileBoostHint", 0x0045eed0),
            [365] = ("CG_DrawRemoteMissileSteerHint + CG_DrawGuidedMissileDetonateHint", 0x0045ede0),
            [366] = ("CG_DrawGuidedMissileInfo (view position)", 0x0045f180),
            [367] = ("CG_DrawGuidedMissileInfo (distance to target)", 0x0045f180),
            [368] = ("CG_DrawGuidedMissileInfo (distance from owner)", 0x0045f180),
            [371] = ("CG_DrawRCBombHints", 0x0045e950), [372] = ("CG_DrawRCBombHints", 0x0045e950),
            [375] = ("CG_DrawRCBombHints", 0x0045e950), [378] = ("CG_DrawTurretPlaceHint", 0x0045f3c0),
            [391] = ("CG_DrawTargetHighlightsFriendly", 0x00466fe0), [402] = ("CG_DrawAirburstCurrentDistance", 0x004614d0),
            [403] = ("CG_DrawAirburstMarkDistance", 0x00461530), [404] = ("CG_DrawAirburstMarkHint", 0x0045e7b0),
            [405] = ("CG_DrawAirburstMarkTimer", 0x00461660),
            [409] = ("CG_DrawPlayerTargetHighlightsLineOfSight", 0x004663c0), [410] = ("CG_DrawTargetHighlights", 0x00466ef0),
        };

    /// <summary>The ported owner draws by id. Id 97 has no case in retail: nothing to draw.</summary>
    internal static readonly Dictionary<int, OwnerDraw> PortedOwnerDraws = new()
    {
        [97] = static (LegacyUiDisplayContext _, int _, uint _, in OwnerDrawArgs _) => { },
        // CG_OwnerDrawText case 0x48 (t6mp CG_DrawCursorhint 007ad9c0).
        [72] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawCursorhint(localClientNum, a.Rect, a.Font, a.Scale, a.Color, a.TextStyle),
        // CG_OwnerDraw case 0x70 (server CG_DrawPlayerLowHealthOverlay 0045cfd0).
        [112] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawPlayerLowHealthOverlay(localClientNum, a.Rect, a.Material, a.Color),
        // CG_OwnerDraw case 0x14a (t6mp 006c5895 -> CG_DrawPlayerDirectionalHitIndicator 007ad3c0).
        [330] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawPlayerDirectionalHitIndicator(localClientNum, a.Rect, a.Material, a.Color),
        // CG_OwnerDrawText case 0x71 (t6mp 005c3d8a -> CG_DrawInvalidCmdHint 007afa50).
        [113] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawInvalidCmdHint(localClientNum, a.Rect, a.Font, a.Scale, a.Color, a.TextStyle),
        // CG_OwnerDrawText case 0x50 (t6mp 005c38ad -> CG_DrawMantleHint 007af5d0).
        [80] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawMantleHint(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        // CG_OwnerDrawText case 0x7b (t6mp 005c3c50 -> CG_DrawPlayerWeaponLowAmmoWarning 005eaee0).
        [123] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawPlayerWeaponLowAmmoWarning(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, a.TextAlignX,
                a.TextAlignY, a.TextAlignMode, a.Material),
        // CG_OwnerDrawText case 0x5a (t6mp 005c3dbe -> CG_DrawCenterString 005953a0).
        [90] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawCenterString(localClientNum, a.Rect, a.Font, a.Scale, a.Color, a.TextStyle),
        // CG_OwnerDrawText cases 0x47, 0x137, 0x17a, 0x194 (t6mp 005c387f, 005c3e84, 005c425b, 005c3ece).
        [71] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawHoldBreathHint(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        [311] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawHoldBreathZoomHint(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        [378] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawTurretPlaceHint(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        [404] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawAirburstMarkHint(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        // CG_OwnerDrawText cases 0x16c / 0x16d (t6mp 005c3efc / 005c3f42): the remote missile hint, then the guided one.
        [364] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawMissileBoostHints(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        [365] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawMissileSteerHints(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle),
        // CG_OwnerDrawText cases 0x16e..0x170 (t6mp 005c4176 / 005c41a9 / 005c41d9): CG_DrawGuidedMissileInfo type 0 / 1 / 2.
        [366] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawGuidedMissileInfo(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, 0),
        [367] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawGuidedMissileInfo(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, 1),
        [368] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawGuidedMissileInfo(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, 2),
        // CG_OwnerDrawText cases 0x173, 0x174, 0x177 (t6mp 005c4209 / 005c423f / 005c4254): CG_DrawRCBombHints with the id.
        [371] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawRCBombHints(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, 371),
        [372] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawRCBombHints(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, 372),
        [375] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawRCBombHints(localClientNum, a.Rect, a.Font, a.Scale, a.TextStyle, 375),
        // CG_OwnerDrawText case 0x14 (t6mp 005c3910 -> CG_DrawPlayerStance 007ac2a0).
        [20] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawPlayerStance(localClientNum, a.Color, a.Font, a.Scale, a.TextStyle),
        // CG_OwnerDraw cases 7 and 0xb (t6mp 006c5438 / 006c5419): not while the scoreboard-type menu is up.
        [7] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
        {
            if (!context.engine.hudDraw.OwnerDrawGaugesHidden())
                context.engine.hudDraw.CG_DrawPlayerHeatValue(localClientNum, a.Rect, a.Color, false);
        },
        [11] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
        {
            if (!context.engine.hudDraw.OwnerDrawGaugesHidden())
                context.engine.hudDraw.CG_DrawPlayerFuelAmmoValue(localClientNum, a.Rect, a.Color);
        },
        // CG_OwnerDrawText case 0x82 (t6mp 005c3bb7 -> CG_DrawFuelTankPercentage 006ccd30).
        [130] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawFuelTankPercentage(localClientNum, a.Rect, a.Font, a.Scale, a.Color, a.TextStyle, a.TextAlignX,
                a.TextAlignY),
        // CG_OwnerDraw cases 0x192, 0x193, 0x195 (t6mp 006c59c4 / 006c59e0 / 006c59ff): the airburst read-outs.
        [402] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawAirburstCurrentDistance(localClientNum, a.Rect, a.Color, a.Material),
        [403] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawAirburstMarkDistance(localClientNum, a.Rect, a.Color, a.Material),
        [405] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawAirburstMarkTimer(localClientNum, a.Rect, a.Material, a.Color),
        // CG_OwnerDraw cases 0x14f / 0x19a, 0x187, 0x199 (t6mp 006c5997, 006c59ab, 006c597e): the target highlights.
        [335] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawTargetHighlights(localClientNum, a.Material, a.Color),
        [410] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawTargetHighlights(localClientNum, a.Material, a.Color),
        [391] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawTargetHighlightsFriendly(localClientNum, a.Material, a.Color),
        [409] = static (LegacyUiDisplayContext context, int localClientNum, uint _, in OwnerDrawArgs a) =>
            context.engine.hudDraw.CG_DrawPlayerTargetHighlightsLineOfSight(localClientNum, a.Material, a.Color),
    };

    readonly LuiCodEngine engine;
    readonly XMemory memory;
    readonly Func<IReadOnlyList<uint>> menus;
    readonly Func<int> realTime;
    readonly LegacyUiExpressionOwner expressions;
    readonly LegacyUiEventScriptOwner events;
    readonly LegacyUiPositionOwner positions;
    readonly HashSet<int> reportedOwnerDraws = [];
    bool reportedTextPaint;

    /// <summary>The animation state machine bound over this context (LuiCodEngine.BindLegacyUiAnimationContexts).</summary>
    internal LegacyUiAnimationOwner? Animations { get; set; }

    /// <summary>dc->blurRadiusOut: the blur the painted menus ask for this frame.</summary>
    internal float blurRadiusOut;

    /// <summary>"cgDC" or "uiDC" (reports only).</summary>
    internal string Name { get; }

    internal LegacyUiDisplayContext(string name, LuiCodEngine engine, XMemory memory, Func<IReadOnlyList<uint>> menus,
        Func<int> realTime, LegacyUiExpressionOwner expressions)
    {
        Name = name;
        this.engine = engine ?? throw new ArgumentNullException(nameof(engine));
        this.memory = memory ?? throw new ArgumentNullException(nameof(memory));
        this.menus = menus ?? throw new ArgumentNullException(nameof(menus));
        this.realTime = realTime ?? throw new ArgumentNullException(nameof(realTime));
        this.expressions = expressions ?? throw new ArgumentNullException(nameof(expressions));
        positions = new LegacyUiPositionOwner(memory);
        events = new LegacyUiEventScriptOwner(memory, (item, expression) => expressions.IsTrue(0, item, expression),
            Item_RunScript, text => engine.Print?.Invoke(text));
    }

    // ---- ILegacyUiAnimationContext ----

    /// <summary>dc->realTime (cgDC: cg.time, CG_DrawActiveFrame server 004acdc0; uiDC: the realtime UI_Refresh is given).</summary>
    public int RealTime => realTime();
    /// <summary>Sys_Milliseconds (timeGetTime - sys_timeBase).</summary>
    public int SystemTime => Lui.Lui.Sys_Milliseconds();
    /// <summary>ui_animSpeedScale.</summary>
    public float SpeedScale => Dvars.Dvar_GetFloat(Dvars.Current.Dvar_FindVar("ui_animSpeedScale"u8));

    public void RequireItemOwner(uint item, uint targetState)
    {
        uint parent = memory.U32(item + L.itemDef_s.parent);
        if (parent == 0 || !menus().Contains(parent))
            throw new HksTrapException(0x006bd050, $"Item_AnimateToState: the item's menu is not registered in {Name}");
    }

    public float EvaluateExpression(uint item, uint expression) => expressions.Float(0, item, expression);
    public void RunEventScript(uint item, uint script) => events.Run(item, script);

    // ---- helpers over the authored memory ----

    uint Dyn(uint window) => memory.U32(window + L.windowDef_t.dynamicFlags);
    void Dyn(uint window, uint value) => memory.W32(window + L.windowDef_t.dynamicFlags, value);
    Vector4 Color(uint address) => new(memory.F32(address), memory.F32(address + 4), memory.F32(address + 8), memory.F32(address + 12));
    void Float(uint address, float value) => memory.W32(address, BitConverter.SingleToUInt32Bits(value));
    string Text(uint pointer) => pointer == 0 ? "" : memory.CString(pointer);
    LuiCodScreenPlacement ScrPlace => engine.hudDraw.scrPlaceView[0];

    static bool DrawOldUi() => Dvars.Dvar_GetBool(Dvars.Current.Dvar_FindVar("ui_drawOldUI"u8));

    /// <summary>Every expression statement of the registered menus and their items (visibility, rectangle, alpha, text),
    /// with the rpnFunctions indices it calls. For censuses.</summary>
    internal IEnumerable<(string Menu, string Item, string Kind, int[] Functions)> ExpressionCensus()
    {
        (string, string, string, int[])? One(string menu, string item, string kind, uint statement) =>
            statement != 0 && memory.U32(statement + L.ExpressionStatement.filename) != 0
                ? (menu, item, kind, expressions.FunctionIndices(statement).ToArray()) : null;
        foreach (uint menu in menus())
        {
            string menuName = Text(memory.U32(menu));
            foreach (var entry in new[] { One(menuName, "", "visible", menu + L.menuDef_t.visibleExp),
                One(menuName, "", "rectX", menu + L.menuDef_t.rectXExp), One(menuName, "", "rectY", menu + L.menuDef_t.rectYExp) })
                if (entry is { } found) yield return found;
            int itemCount = memory.I32(menu + L.menuDef_t.itemCount);
            uint items = memory.U32(menu + L.menuDef_t.items);
            for (int i = 0; i < itemCount; ++i)
            {
                uint item = memory.U32(items + (uint)i * 4);
                string itemName = Text(memory.U32(item));
                var statements = new List<(string, uint)> { ("visible", item + L.itemDef_s.visibleExp), ("alpha", item + L.itemDef_s.forecolorAExp) };
                uint rect = memory.U32(item + L.itemDef_s.rectExpData);
                for (uint axis = 0; rect != 0 && axis < 4; ++axis)
                    statements.Add(("rect" + "XYWH"[(int)axis], rect + axis * L.ExpressionStatement.Size));
                if (memory.I32(item + L.itemDef_s.dataType) is 1 or 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16 or 18 or 20 or 22)
                {
                    uint text = memory.U32(item + L.itemDef_s.typeData);
                    uint textExpression = text == 0 ? 0 : memory.U32(text + L.textDef_s.textExpData);
                    if (textExpression != 0) statements.Add(("text", textExpression));
                }
                foreach (var (kind, statement) in statements)
                    if (One(menuName, itemName, kind, statement) is { } found) yield return found;
            }
        }
    }

    // ===== server 006d0d70: Menu_PaintAll =====
    internal void Menu_PaintAll(int localClientNum)
    {
        if (!DrawOldUi())
            return;
        blurRadiusOut = 0.0f;
        // captureFunc (a mouse capture) is never set: no legacy menu takes input in the port.
        foreach (uint menu in menus())
            Menu_Paint(localClientNum, menu);       // none of them is on the open-menu stack (it is empty)
    }

    // ===== server 006cfaa0: Menu_IsVisible =====
    internal bool Menu_IsVisible(int localClientNum, uint menu)
    {
        if ((Dyn(menu) >> 2 & 1) == 0)
            return false;
        uint staticFlags = memory.U32(menu + L.windowDef_t.staticFlags);
        // With the cgame running (clientUIActives flags bit 5): 0x20000000 hides the menu under the scope overlay
        // (CG_ScopeIsOverlayed, t6zm 004d43a0 / t6mp 006a4a40), 0x10000000 while flashbanged (CG_Flashbanged, t6zm 005f3d20)
        // or flared (CG_Flared, t6zm 006a36a0). t6zm Menu_IsVisible 004fde40 is t6mp 00427df0 byte for byte.
        if ((engine.clientUIActiveFlags >> 5 & 1) != 0 && (staticFlags & 0x30000000) != 0)
        {
            var cg = engine.cgArray ?? throw new HksTrapException(0x006cfaa0, "Menu_IsVisible: the cgame runs without cgArray");
            if ((staticFlags & 0x20000000) != 0 && LuiCod.CG_IsScoped_desc(cg, cg.predictedPlayerState))
                return false;
            if ((staticFlags & 0x10000000) != 0 && (LuiCod.CG_IsFlashed_desc(cg) || LuiCod.CG_IsFlashedByTactical_desc(cg)))
                return false;
        }
        if ((staticFlags & 0x40000000) == 0 || (engine.keyCatchers & 8) == 0)
        {
            ulong visibility = engine.visibilityBits[localClientNum];
            ulong show = memory.U32(menu + L.menuDef_t.showBits) | (ulong)memory.U32(menu + L.menuDef_t.showBits + 4) << 32;
            ulong hide = memory.U32(menu + L.menuDef_t.hideBits) | (ulong)memory.U32(menu + L.menuDef_t.hideBits + 4) << 32;
            if ((show & visibility) == show && (hide | visibility) == hide)
            {
                uint visible = menu + L.menuDef_t.visibleExp;
                // The expression's item is an uninitialised stack itemDef in retail: no item.
                return memory.U32(visible + L.ExpressionStatement.filename) == 0 || expressions.IsTrue(localClientNum, 0, visible);
            }
        }
        return false;
    }

    // ===== server 006d0710: Menu_Paint =====
    internal bool Menu_Paint(int localClientNum, uint menu)
    {
        if (!DrawOldUi())
            return false;
        if (memory.I32(menu + L.menuDef_t.ui3dWindowId) >= 0)
            throw new HksTrapException(0x006d0710, $"Menu_Paint: menu '{Text(memory.U32(menu))}' paints into a UI3D window");
        // ScopedScrPlaceViewStack: outside a UI3D window the pushed placement is the context's own.
        if (!Menu_IsVisible(localClientNum, menu))
            return false;
        int itemCount = memory.I32(menu + L.menuDef_t.itemCount);
        uint items = memory.U32(menu + L.menuDef_t.items);
        uint Item(int index) => memory.U32(items + (uint)index * 4);
        // A menu none of whose items could show (all decorations with a zero alpha, none animating) is not painted.
        bool any = false;
        for (int i = 0; i < itemCount && !any; ++i)
        {
            uint item = Item(i);
            if ((memory.U32(item + L.windowDef_t.staticFlags) & 0x100000) == 0)
                any = true;
            uint animation = memory.U32(item + L.itemDef_s.animInfo);
            if (animation != 0 && memory.I32(animation + L.UIAnimInfo.animating) != 0)
                any = true;
            if (BitConverter.Int64BitsToDouble(0x3eb0c6f7a0b5ed8d) < (double)memory.F32(item + L.windowDef_t.foreColor + 12))
                any = true;
        }
        if (itemCount > 0 && !any)
            return false;
        if (memory.U32(menu + L.menuDef_t.soundName) != 0)
            throw new HksTrapException(0x006d0710, $"Menu_Paint: menu '{Text(memory.U32(menu))}' plays a sound (UI_PlaySound)");
        float blur = memory.F32(menu + L.menuDef_t.blurRadius);
        if (blur != 0.0f)
            blurRadiusOut = MathF.Sqrt(blurRadiusOut * blurRadiusOut + blur * blur);
        bool splitscreenScale = (memory.U32(menu + L.windowDef_t.staticFlags) & 0x4000000) != 0;
        if (splitscreenScale)
            engine.hudDraw.cg_hudSplitscreenScale = 1.0f;
        for (int i = 0; i < itemCount; ++i)
        {
            uint animation = memory.U32(Item(i) + L.itemDef_s.animInfo);
            if (animation != 0 && memory.I32(animation + L.UIAnimInfo.animating) != 0)
                (Animations ?? throw new HksTrapException(0x006bcf40, $"Item_UpdateAnimation: {Name} has no animation owner"))
                    .Update(Item(i));
        }
        // Menu_PerformTransitionEffects (server 006cfbb0): the open / close slide and fade.
        if ((Dyn(menu) & 0xe2000) != 0)
            throw new HksTrapException(0x006cfbb0, $"Menu_PerformTransitionEffects: menu '{Text(memory.U32(menu))}' is in an open / close transition");
        uint rectX = menu + L.menuDef_t.rectXExp, rectY = menu + L.menuDef_t.rectYExp;
        if (memory.U32(rectX + L.ExpressionStatement.filename) != 0)
            Float(menu + L.windowDef_t.rect, expressions.Float(localClientNum, 0, rectX));
        if (memory.U32(rectY + L.ExpressionStatement.filename) != 0)
            Float(menu + L.windowDef_t.rect + 4, expressions.Float(localClientNum, 0, rectY));
        positions.Update(menu, 0);                              // Menu_UpdatePosition (server 006d8cb0)
        uint background = memory.U32(menu + L.windowDef_t.background);
        if (memory.I32(menu + L.menuDef_t.fullScreen) != 0 && background != 0)
            DrawStretchPic(0.0f, 0.0f, 640.0f, 480.0f, memory.I32(menu + L.windowDef_t.rect + L.rectDef_s.horzAlign),
                memory.I32(menu + L.windowDef_t.rect + L.rectDef_s.vertAlign), 0, 0, 1, 1, Vector4.One, background);
        Window_Paint(menu, -1, 0);
        bool fading = (Dyn(menu) & 0x82000) != 0;
        for (int i = 0; i < itemCount; ++i)
        {
            if (memory.I32(menu + L.menuDef_t.fadeTimeCounter) == -3)
                break;
            uint item = Item(i);
            if (!fading)
            {
                Item_Paint(localClientNum, item);
                continue;
            }
            // A menu fading in or out multiplies its alpha into its items for the paint; only the fore alpha is put back.
            float menuAlpha = memory.F32(menu + L.windowDef_t.foreColor + 12);
            float fore = memory.F32(item + L.windowDef_t.foreColor + 12);
            Float(item + L.windowDef_t.foreColor + 12, fore * menuAlpha);
            Float(item + L.windowDef_t.borderColor + 12, menuAlpha * memory.F32(item + L.windowDef_t.borderColor + 12));
            Float(item + L.windowDef_t.backColor + 12, menuAlpha * memory.F32(item + L.windowDef_t.backColor + 12));
            Item_Paint(localClientNum, item);
            Float(item + L.windowDef_t.foreColor + 12, fore);
        }
        memory.Copy(menu + L.windowDef_t.rect, menu + L.menuDef_t.initialRectInfo, 8);     // rect.x / rect.y
        if (splitscreenScale)
            engine.hudDraw.cg_hudSplitscreenScale = 1.0f;
        return true;
    }

    // ===== server 006d8a80: Item_EnableShowViaDvar =====
    internal bool Item_EnableShowViaDvar(uint item, int flag)
    {
        uint enable = memory.U32(item + L.itemDef_s.enableDvar), test = memory.U32(item + L.itemDef_s.dvarTest);
        if (enable == 0 || memory.U8(enable) == 0 || test == 0 || memory.U8(test) == 0)
            return true;
        int dvarFlags = memory.I32(item + L.itemDef_s.dvarFlags);
        byte[] value = Dvars.Dvar_GetVariantString(Dvars.Current.Dvar_FindVar(Encoding.Latin1.GetBytes(Text(test))));
        var cursor = BgCharPtr.Of(Encoding.Latin1.GetBytes(Text(enable)));
        while (String_Parse(ref cursor, out byte[] token))
        {
            if (token.Length == 1 && token[0] == (byte)';')
                continue;
            if (BgParse.I_stricmp(value, token) == 0)
                return (dvarFlags & flag) != 0;
        }
        return (dvarFlags & flag) == 0;
    }

    // ===== server 006d89d0: Item_IsVisible =====
    internal bool Item_IsVisible(int localClientNum, uint item)
    {
        if ((Dyn(item) >> 2 & 1) == 0)
            return false;
        if ((memory.I32(item + L.itemDef_s.dvarFlags) & 0xc) != 0 && !Item_EnableShowViaDvar(item, 4))
            return false;
        ulong visibility = engine.visibilityBits[localClientNum];
        ulong show = memory.U32(item + L.itemDef_s.showBits) | (ulong)memory.U32(item + L.itemDef_s.showBits + 4) << 32;
        ulong hide = memory.U32(item + L.itemDef_s.hideBits) | (ulong)memory.U32(item + L.itemDef_s.hideBits + 4) << 32;
        if ((show & visibility) != show || (hide | visibility) != hide)
            return false;
        uint visible = item + L.itemDef_s.visibleExp;
        return memory.U32(visible + L.ExpressionStatement.filename) == 0 || expressions.IsTrue(localClientNum, item, visible);
    }

    // ===== server 006cf170: Item_Paint =====
    internal void Item_Paint(int localClientNum, uint item)
    {
        uint menu = memory.U32(item + L.itemDef_s.parent);
        if (memory.I32(item + L.windowDef_t.ownerDrawFlags) != 0)
            Dyn(item, Dyn(item) | 4);
        if ((memory.I32(item + L.itemDef_s.dvarFlags) & 0xc) != 0 && !Item_EnableShowViaDvar(item, 4))
        {
            uint flags = Dyn(item);
            if ((flags >> 2 & 1) == 0 || (flags >> 1 & 1) == 0)
                return;
            // A focused item its dvar hides passes the focus on (Menu_HandleKey 0x9b).
            throw new HksTrapException(0x006cf170, "Item_Paint: a focused legacy item is hidden by its dvar (menu focus is not ported)");
        }
        uint alpha = item + L.itemDef_s.forecolorAExp;
        if (memory.U32(alpha + L.ExpressionStatement.filename) != 0)
            Float(item + L.windowDef_t.foreColor + 12, expressions.Float(localClientNum, item, alpha));
        if (!Item_IsVisible(localClientNum, item))
            return;
        uint rectExpressions = memory.U32(item + L.itemDef_s.rectExpData);
        uint animation = memory.U32(item + L.itemDef_s.animInfo);
        if (rectExpressions != 0 && (animation == 0 || memory.I32(animation + L.UIAnimInfo.animating) == 0))
            for (uint axis = 0; axis < 4; ++axis)
            {
                uint expression = rectExpressions + axis * L.ExpressionStatement.Size;
                if (memory.U32(expression + L.ExpressionStatement.filename) == 0)
                    continue;
                float value = expressions.Float(localClientNum, item, expression);
                if (axis < 2)
                    value += memory.F32(menu + L.windowDef_t.rect + axis * 4);
                Float(item + L.windowDef_t.rect + axis * 4, value);
            }
        int type = memory.I32(item + L.itemDef_s.type);
        byte style = memory.U8(item + L.windowDef_t.style);
        if (style == 5)
            throw new HksTrapException(0x006cf170, "Item_Paint: a dvar-shader window (style 5) is not ported");
        if (type == 2)
            throw new HksTrapException(0x006cf170, "Item_Paint: an image item (type 2) is not ported");
        Window_Paint(item, type, item);
        switch (type)
        {
            case 0:
                return;
            case 1:
            case 3:
                Item_Text_Paint(item);
                return;
            case 6:
            case 0x12:
            case 0x14:
                Item_OwnerDraw_Paint(localClientNum, item);
                return;
            default:
                throw new HksTrapException(0x006cf170, $"Item_Paint: item type {type} is not ported");
        }
    }

    // ===== server 006ca5d0: Item_Text_Paint (interim: reported once, draws nothing) =====
    void Item_Text_Paint(uint item)
    {
        if (reportedTextPaint)
            return;
        reportedTextPaint = true;
        engine.Print?.Invoke($"{Name}: Item_Text_Paint (server 006ca5d0) is not ported: the text item of menu " +
            $"'{Text(memory.U32(memory.U32(item + L.itemDef_s.parent)))}' is not drawn.\n");
    }

    // ===== server 006bb5d0: Fade =====
    void Fade(ref uint flags, uint value, float clamp, uint nextTime, int offsetTime, float fadeAmount, float fadeInAmount)
    {
        if ((flags & 0x30) == 0 || memory.I32(nextTime) >= RealTime)
            return;
        memory.W32(nextTime, unchecked((uint)(RealTime + offsetTime)));
        float current = memory.F32(value);
        if ((flags & 0x10) == 0)
        {
            Float(value, fadeInAmount + current);
            if (clamp <= fadeInAmount + current)
            {
                Float(value, clamp);
                flags &= 0xffffffdf;
            }
        }
        else
        {
            Float(value, current - fadeAmount);
            if (current - fadeAmount <= 0.0f)
                flags &= 0xffffffeb;
        }
    }

    // ===== server 006bb630: Window_Paint (item 0: a menu's own window) =====
    void Window_Paint(uint window, int itemType, uint item)
    {
        byte style = memory.U8(window + L.windowDef_t.style), border = memory.U8(window + L.windowDef_t.border);
        if (style == 0 && border == 0)
            return;
        if (border != 0)
            throw new HksTrapException(0x006bb630, $"Window_Paint: a window border (style {border}) is not ported");
        if (style == 12)
            style = 3;
        if (style != 3)
            throw new HksTrapException(0x006bb630, $"Window_Paint: window style {style} is not ported");
        if (item == 0)
            throw new HksTrapException(0x006bb630, "Window_Paint: a menu window with a shader style (retail reads the item's parent)");
        if (itemType == 0x11)
            throw new HksTrapException(0x006bb630, "Window_Paint: the pulsing button window (item type 17) is not ported");
        // The authored colour only when the window set one (0x10000) or its menu fades out (0x2000).
        uint parent = memory.U32(item + L.itemDef_s.parent);
        Vector4 color = (Dyn(parent) & 0x2000) == 0 && (Dyn(window) & 0x10000) == 0
            ? Vector4.One : Color(window + L.windowDef_t.foreColor);
        if (memory.F32(window + L.windowDef_t.rotation) != 0.0f)
            throw new HksTrapException(0x006a3d70, "UI_DrawHandlePicRotated: a rotated legacy window is not ported");
        uint rect = window + L.windowDef_t.rect;
        UI_DrawHandlePic(memory.F32(rect), memory.F32(rect + 4), memory.F32(rect + 8), memory.F32(rect + 12),
            memory.I32(rect + L.rectDef_s.horzAlign), memory.I32(rect + L.rectDef_s.vertAlign), color,
            memory.U32(window + L.windowDef_t.background));
    }

    // ===== server 006ce730: Item_OwnerDraw_Paint =====
    // The item's fade (the menu's fadeAmount / fadeInAmount / fadeClamp / fadeCycle on the fore alpha), then the draw
    // colour and UI_OwnerDraw / UI_OwnerDrawText, which run CG_OwnerDraw / CG_OwnerDrawText while the cgame is active
    // (clientUIActives.flags bit 5). The focus pulse, the disabled colour and the text of the text owner draws belong
    // to the draw functions' callers and arrive with them.
    void Item_OwnerDraw_Paint(int localClientNum, uint item)
    {
        uint menu = memory.U32(item + L.itemDef_s.parent);
        uint flags = Dyn(item);
        Fade(ref flags, item + L.windowDef_t.foreColor + 12, memory.F32(menu + L.menuDef_t.fadeClamp), item + L.windowDef_t.nextTime,
            memory.I32(menu + L.menuDef_t.fadeCycle), memory.F32(menu + L.menuDef_t.fadeAmount), memory.F32(menu + L.menuDef_t.fadeInAmount));
        Dyn(item, flags);
        if ((flags >> 2 & 1) != 0 && (flags >> 1 & 1) != 0)
            throw new HksTrapException(0x006ce730, "Item_OwnerDraw_Paint: a focused owner-draw item (menu focus is not ported)");
        if ((engine.clientUIActiveFlags >> 5 & 1) == 0)
            return;
        int ownerDraw = memory.I32(item + L.windowDef_t.ownerDraw);
        if (PortedOwnerDraws.TryGetValue(ownerDraw, out var draw))
        {
            // The text definition of the text-like data types (ptVar38 in the recovered body).
            uint text = memory.I32(item + L.itemDef_s.dataType) is 1 or 3 or 4 or 5 or 7 or 8 or 9 or 10 or 11 or 12 or 13 or 14 or 15 or 16
                or 18 or 20 or 22 ? memory.U32(item + L.itemDef_s.typeData) : 0;
            Vector4 fore = Color(item + L.windowDef_t.foreColor), color = fore;
            int now = RealTime;
            // textStyle 1 (blinking): every other 256 ms the colour pulses towards 80 %.
            if (text != 0 && memory.I32(text + L.textDef_s.textStyle) == 1 && ((now + (now >> 31 & 0xff)) >> 8 & 1) == 0)
                color = LerpColor(fore, fore * 0.8f, (MathF.Sin((float)(now / 0x4b)) + 1.0f) * 0.5f);
            if ((memory.I32(item + L.itemDef_s.dvarFlags) & 3) != 0 && !Item_EnableShowViaDvar(item, 1))
                color = Color(menu + L.menuDef_t.disableColor);
            // An item text or text expression takes Item_Text_Paint first and moves the owner draw behind the text. The
            // item's dvar only supplies the `text` argument of UI_OwnerDrawText, which no ported case reads (the dead
            // screen's quote, id 97, has one and no case).
            if (text != 0 && (memory.U32(text + L.textDef_s.text) != 0 || memory.U32(text + L.textDef_s.textExpData) != 0))
                throw new HksTrapException(0x006ce730, $"Item_OwnerDraw_Paint: owner draw {ownerDraw} has its own text or text expression (not ported)");
            // UI_GetFontHandle(scrPlace, textDef->fontEnum, textDef->textscale); an item without a text definition takes
            // UI_GetFontHandleDefault, which no ported owner draw of such an item reads (0 here).
            uint font = text == 0 ? 0 : engine.hudDraw.UI_GetFontHandle(ScrPlace, memory.I32(text + L.textDef_s.fontEnum),
                memory.F32(text + L.textDef_s.textscale));
            LuiCodHudDraw.Rect RectOf(uint rect) => new(memory.F32(rect), memory.F32(rect + 4), memory.F32(rect + 8), memory.F32(rect + 12),
                memory.I32(rect + L.rectDef_s.horzAlign), memory.I32(rect + L.rectDef_s.vertAlign));
            var args = new OwnerDrawArgs(RectOf(item + L.windowDef_t.rect), RectOf(menu + L.windowDef_t.rect), color,
                memory.U32(item + L.windowDef_t.background), font, text == 0 ? 0.0f : memory.F32(text + L.textDef_s.textscale),
                text == 0 ? 0 : memory.I32(text + L.textDef_s.textStyle), text == 0 ? 0.0f : memory.F32(text + L.textDef_s.textalignx),
                text == 0 ? 0.0f : memory.F32(text + L.textDef_s.textaligny), text == 0 ? 0 : memory.I32(text + L.textDef_s.textAlignMode));
            draw(this, localClientNum, item, args);
            return;
        }
        if (!reportedOwnerDraws.Add(ownerDraw))
            return;
        string function = HudOwnerDraws.TryGetValue(ownerDraw, out var known)
            ? $"{known.Function}, server {known.Address:x8}" : "not one of the HUD menu lists' ids";
        engine.Print?.Invoke($"{Name}: owner draw {ownerDraw} ({function}) is not ported: item " +
            $"'{Text(memory.U32(item))}' of menu '{Text(memory.U32(menu))}' is not drawn.\n");
    }

    // ===== server 006bb2b0: LerpColor: a + (b - a) * t, each component clamped to 0..1 =====
    static Vector4 LerpColor(Vector4 a, Vector4 b, float t)
    {
        static float One(float a, float b, float t)
        {
            float v = (b - a) * t + a;
            return v < 0.0f ? 0.0f : 1.0f < v ? 1.0f : v;
        }
        return new(One(a.X, b.X, t), One(a.Y, b.Y, t), One(a.Z, b.Z, t), One(a.W, b.W, t));
    }

    // ===== server 0050fce0: ScrPlace_ApplyRect =====
    internal static void ScrPlace_ApplyRect(LuiCodScreenPlacement p, ref float x, ref float y, ref float w, ref float h,
        int horzAlign, int vertAlign)
    {
        float scale = p.hudSplitscreenScale;
        x *= scale; y *= scale; w *= scale; h *= scale;
        bool horizontalDone = false;
        switch (horzAlign)
        {
            case 1: x = p.scaleVirtualToReal.X * x + p.realViewableMin.X; break;
            case 2: x = p.scaleVirtualToReal.X * x + p.realViewportSize.X * 0.5f + p.realViewportBase.X; break;
            case 3: x = p.scaleVirtualToReal.X * x + p.realViewableMax.X; break;
            case 4:
                // As retail computes it: (base + scale) * x, not scale * x + base.
                x = (p.realViewportBase.X + p.scaleVirtualToFull.X) * x;
                w = p.scaleVirtualToFull.X * w;
                horizontalDone = true;
                break;
            case 5: horizontalDone = true; break;
            case 6:
                x *= p.scaleRealToVirtual.X;
                w *= p.scaleRealToVirtual.X;
                horizontalDone = true;
                break;
            case 7: x = (p.realViewableMax.X + p.realViewableMin.X) * 0.5f + p.scaleVirtualToReal.X * x; break;
            case 8: x = p.scaleVirtualToReal.X * x + p.realTweakableMin.X; break;
            case 9: x = (p.realTweakableMax.X + p.realTweakableMin.X) * 0.5f + p.scaleVirtualToReal.X * x; break;
            case 10: x = p.scaleVirtualToReal.X * x + p.realTweakableMax.X; break;
            default: x = p.scaleVirtualToReal.X * x + p.subScreen.X; break;
        }
        if (!horizontalDone)
            w = p.scaleVirtualToReal.X * w;
        switch (vertAlign)
        {
            case 1: y = p.scaleVirtualToReal.Y * y + p.realViewableMin.Y; h = p.scaleVirtualToReal.Y * h; return;
            case 2: y = p.realViewportSize.Y * 0.5f + p.scaleVirtualToReal.Y * y + p.realViewportBase.Y; h = p.scaleVirtualToReal.Y * h; return;
            case 3: y = p.scaleVirtualToReal.Y * y + p.realViewableMax.Y; h = p.scaleVirtualToReal.Y * h; return;
            case 4: y = (p.realViewportBase.Y + p.scaleVirtualToFull.Y) * y; h = p.scaleVirtualToFull.Y * h; return;
            case 5: return;
            case 6: y *= p.scaleRealToVirtual.Y; h *= p.scaleRealToVirtual.Y; return;
            case 7: y = (p.realViewableMax.Y + p.realViewableMin.Y) * 0.5f + p.scaleVirtualToReal.Y * y; h = p.scaleVirtualToReal.Y * h; return;
            case 8: y = p.scaleVirtualToReal.Y * y + p.realTweakableMin.Y; h = p.scaleVirtualToReal.Y * h; return;
            case 9: y = (p.realTweakableMax.Y + p.realTweakableMin.Y) * 0.5f + p.scaleVirtualToReal.Y * y; h = p.scaleVirtualToReal.Y * h; return;
            case 10: y = p.scaleVirtualToReal.Y * y + p.realTweakableMax.Y; h = p.scaleVirtualToReal.Y * h; return;
            default: y = p.scaleVirtualToReal.Y * y + p.subScreen.Y; h = p.scaleVirtualToReal.Y * h; return;
        }
    }

    // ===== server 004d0060: CL_DrawStretchPicDPInternal (r_dualPlay is not a PC feature) =====
    internal void DrawStretchPic(float x, float y, float w, float h, int horzAlign, int vertAlign, float s1, float t1,
        float s2, float t2, Vector4 color, uint material)
    {
        if (color.W == 0.0f)
            return;
        ScrPlace_ApplyRect(ScrPlace, ref x, ref y, ref w, ref h, horzAlign, vertAlign);
        engine.hudDraw.R_AddCmdDrawStretchPic(x, y, w, h, s1, t1, s2, t2, color, material);
    }

    // ===== server 006a3cd0: UI_DrawHandlePic (a negative width or height mirrors the picture) =====
    internal void UI_DrawHandlePic(float x, float y, float w, float h, int horzAlign, int vertAlign, Vector4 color, uint material)
    {
        float s1 = 0.0f, s2 = 1.0f, t1 = 0.0f, t2 = 1.0f;
        if (!(0.0f <= w)) { w = -w; s1 = 1.0f; s2 = 0.0f; }
        if (!(0.0f <= h)) { h = -h; t1 = 1.0f; t2 = 0.0f; }
        DrawStretchPic(x, y, w, h, horzAlign, vertAlign, s1, t1, s2, t2, color, material);
    }

    // ===== server 006bb400: String_Parse (Com_ParseOnLine; false at the end of the text) =====
    static bool String_Parse(ref BgCharPtr p, out byte[] token)
    {
        var info = BgParse.Com_ParseOnLine(ref p);
        token = [];
        if (p.IsNull)
            return false;
        int length = Array.IndexOf(info.token, (byte)0);
        token = info.token.AsSpan(0, length < 0 ? info.token.Length : length).ToArray();
        if (token.Length != 0 && token[0] == (byte)'@')
            throw new HksTrapException(0x006bb400, "String_Parse: a localized ('@') menu script token is not ported");
        return true;
    }

    // ===== server 006bb4f0: Command_Parse =====
    // The text up to and including the next ';' outside quotes (at most 0x3ff characters); a command that is exactly
    // one quoted string loses its quotes. False when nothing was read.
    static bool Command_Parse(ref BgCharPtr p, out byte[] command)
    {
        var buffer = new List<byte>();
        int firstQuote = -1, lastQuote = -1, firstText = -1, lastText = -1, quotes = 0;
        command = [];
        while (p[0] != 0)
        {
            if (buffer.Count == 0x3ff)
                return false;
            byte c = p[0];
            int at = buffer.Count;
            buffer.Add(c);
            if (c == (byte)'"' && (p.Pos == 0 || p[-1] != (byte)'\\'))
            {
                ++quotes;
                lastQuote = at;
                if (firstQuote < 0) firstQuote = at;
            }
            if (c != (byte)' ' && c != (byte)'\t')
            {
                if (firstText < 0) firstText = at;
                if (c != (byte)';') lastText = at;
            }
            p = p.Add(1);
            if (c == (byte)';' && (quotes & 1) == 0)
                break;
        }
        if (quotes == 2 && firstQuote >= 0 && lastQuote >= 0 && firstQuote == firstText && lastQuote == lastText)
        {
            buffer[firstQuote] = (byte)' ';
            buffer[lastQuote] = (byte)' ';
        }
        command = buffer.ToArray();
        return buffer.Count > 0;
    }

    // ===== server 006c1480: Item_RunScript =====
    // The commands of the 52-entry commandList the HUD scripts use; any other command (and UI_RunMenuScript's
    // fallback) is a loud trap.
    internal void Item_RunScript(uint item, string script)
    {
        if (item == 0 || script.Length == 0)
            return;
        var cursor = BgCharPtr.Of(Encoding.Latin1.GetBytes(script));
        BgParse.Com_BeginParseSession("Item_RunScript"u8.ToArray());
        try
        {
            while (String_Parse(ref cursor, out byte[] token))
            {
                if (token.Length == 1 && token[0] == (byte)';')
                    continue;
                string command = Encoding.Latin1.GetString(token);
                if (command.Equals("changeState", StringComparison.OrdinalIgnoreCase))
                    Script_ChangeState(item, ref cursor);
                else if (command.Equals("execnow", StringComparison.OrdinalIgnoreCase))
                    Script_ExecNow(item, ref cursor);
                else
                    throw new HksTrapException(0x006c1480, $"Item_RunScript: the menu script command '{command}' is not ported " +
                        $"(script \"{script.Trim()}\")");
            }
        }
        finally { BgParse.Com_EndParseSession(); }
    }

    // ===== server 006c00d0: Script_ChangeState: changeState <state> <milliseconds> =====
    void Script_ChangeState(uint item, ref BgCharPtr cursor)
    {
        if (!String_Parse(ref cursor, out byte[] stateName) || !String_Parse(ref cursor, out byte[] duration))
            return;
        int milliseconds = Atoi(duration);
        uint state = Item_FindStateByName(item, Encoding.Latin1.GetString(stateName));
        if (state != 0)
            (Animations ?? throw new HksTrapException(0x006bd050, $"Item_AnimateToState: {Name} has no animation owner"))
                .Animate(item, state, milliseconds);
    }

    // The C runtime's atoi: leading white space, a sign, decimal digits.
    static int Atoi(ReadOnlySpan<byte> text)
    {
        int i = 0;
        while (i < text.Length && (text[i] == ' ' || (text[i] >= 9 && text[i] <= 13))) ++i;
        bool negative = false;
        if (i < text.Length && (text[i] == '-' || text[i] == '+')) negative = text[i++] == '-';
        int value = 0;
        for (; i < text.Length && text[i] >= '0' && text[i] <= '9'; ++i)
            value = unchecked(value * 10 + (text[i] - '0'));
        return negative ? unchecked(-value) : value;
    }

    // ===== server 006bc8d0: Item_FindStateByName =====
    internal uint Item_FindStateByName(uint item, string name)
    {
        uint animation = item == 0 ? 0 : memory.U32(item + L.itemDef_s.animInfo);
        if (animation == 0)
            return 0;
        int count = memory.I32(animation + L.UIAnimInfo.animStateCount);
        uint states = memory.U32(animation + L.UIAnimInfo.animStates);
        for (int i = 0; i < count; ++i)
        {
            uint state = memory.U32(states + (uint)i * 4);
            uint stateName = memory.U32(state + L.animParamsDef_t.name);
            if (stateName != 0 && string.Equals(name, memory.CString(stateName), StringComparison.OrdinalIgnoreCase))
                return state;
        }
        return 0;
    }

    // ===== server 006c0660: Script_ExecNow: the command text runs at once, with the item for its expressions =====
    void Script_ExecNow(uint item, ref BgCharPtr cursor)
    {
        if (!Command_Parse(ref cursor, out byte[] command))
            return;
        engine.Cmd.Cbuf_ExecuteBufferInternal(0, 0, item, [.. command, (byte)'\n']);
    }
}
