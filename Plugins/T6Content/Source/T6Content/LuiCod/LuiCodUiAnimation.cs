using T6.Content.Hks;
using L = T6.Content.Loader.L;

namespace T6.Content.LuiCod;

internal sealed partial class LuiCodEngine
{
    LegacyUiAnimationOwner? frontendAnimationOwner;
    LegacyUiAnimationOwner? hudAnimationOwner;

    // Binding requires the actual MenuDef display context, including expression,
    // event and paint publication. A LUI-only renderer is not a valid owner.
    internal void BindLegacyUiAnimationContexts(ILegacyUiAnimationContext frontend,
        ILegacyUiAnimationContext hud)
    {
        ArgumentNullException.ThrowIfNull(frontend);
        ArgumentNullException.ThrowIfNull(hud);
        var memory = Assets?.Database.Memory ??
            throw new HksTrapException(0x00433390, "legacy UI animation binding requires asset memory");
        frontendAnimationOwner?.Clear();
        hudAnimationOwner?.Clear();
        frontendAnimationOwner = new(memory, frontend);
        hudAnimationOwner = new(memory, hud);
        if (frontend is LegacyUiDisplayContext frontendDisplay) frontendDisplay.Animations = frontendAnimationOwner;
        if (hud is LegacyUiDisplayContext hudDisplay) hudDisplay.Animations = hudAnimationOwner;
    }

    /// <summary>uiInfoArray[0].uiDC and cgDC[0] (LegacyUiDisplayContext), once the level's menus are registered.</summary>
    internal LegacyUiDisplayContext? LegacyFrontendDisplay { get; private set; }
    internal LegacyUiDisplayContext? LegacyHudDisplay { get; private set; }

    // The display contexts over the registered menus: CG_Init, after CG_LoadHudMenu and UI_LoadIngameMenus. The
    // expression interpreter needs the zone's expressions/functions.txt (the function indices of the authored RPN).
    internal void MountLegacyUiDisplayContexts()
    {
        if (Assets is null) return;
        var memory = Assets.Database.Memory;
        var functions = Assets.FindRawFile("expressions/functions.txt") ??
            throw new HksTrapException(0x008c5c00, "the legacy UI expressions need the zone's expressions/functions.txt");
        var expressions = LegacyUiExpressionOwner.FromRawFile(memory, functions.Bytes);
        LegacyFrontendDisplay = new LegacyUiDisplayContext("uiDC", this, memory, () => [.. legacyUiMenus.Values],
            Lui.Lui.Sys_Milliseconds, expressions);
        LegacyHudDisplay = new LegacyUiDisplayContext("cgDC", this, memory, () => legacyHudMenuOrder,
            () => cgArray?.time ?? throw new HksTrapException(0x004acdc0, "cgDC.realTime has no cgame clock"), expressions);
        BindLegacyUiAnimationContexts(LegacyFrontendDisplay, LegacyHudDisplay);
    }

    internal void UnmountLegacyUiDisplayContexts()
    {
        RetireLegacyUiAnimationContexts();
        LegacyFrontendDisplay = LegacyHudDisplay = null;
    }

    internal void AdvanceLegacyUiAnimations()
    {
        frontendAnimationOwner?.Advance();
        hudAnimationOwner?.Advance();
    }

    internal void RetireLegacyUiAnimationContexts()
    {
        frontendAnimationOwner?.Clear();
        hudAnimationOwner?.Clear();
        frontendAnimationOwner = hudAnimationOwner = null;
    }

    // CScr_AnimateUI0050a0f0 -> UI_AnimateItem00433390. The first call
    // uses UI_GetContext00476cf0, the second cgDC[localClientNum].
    internal void AnimateLegacyUi(int localClient, string menuName, string itemName,
        string stateName, int milliseconds, bool systemTime = false)
    {
        if (localClient != 0)
            throw new HksTrapException(0x0050a0f0, "animateui local UI context is not admitted");
        uint hash = LegacyMenuHash(menuName);
        AnimateLegacyMenu(legacyUiMenus.GetValueOrDefault(hash), menuName, itemName, stateName, milliseconds, frontendAnimationOwner, systemTime);
        AnimateLegacyMenu(legacyHudMenus.GetValueOrDefault(hash), menuName, itemName, stateName, milliseconds, hudAnimationOwner, systemTime);
    }

    // CL_SpectatorInput uses cgDC only; frontend menus with matching names
    // must not receive spectator HUD animation or establish its display owner.
    internal void AnimateLegacyHudUi(int localClient, string menuName, string itemName,
        string stateName, int milliseconds)
    {
        if (localClient != 0)
            throw new HksTrapException(0x00433390, "spectator HUD local UI context is not admitted");
        AnimateLegacyMenu(legacyHudMenus.GetValueOrDefault(LegacyMenuHash(menuName)),
            menuName, itemName, stateName, milliseconds, hudAnimationOwner);
    }

    // UI_AnimateItemInternal: NULL menu is an ordinary source return. Item
    // selectors starting '*' select every item (not a prefix match). Item and
    // state names compare case-insensitively; missing matches warn and return.
    void AnimateLegacyMenu(uint menu, string menuName, string itemName, string stateName, int milliseconds,
        LegacyUiAnimationOwner? owner, bool systemTime = false)
    {
        if (menu == 0) return;
        var z = Assets?.Database.Memory ??
            throw new HksTrapException(0x00433390, "legacy UI registry has no asset memory owner");
        bool itemFound = false;
        bool stateFound = false;
        int count = z.I32(menu + L.menuDef_t.itemCount);
        uint items = z.U32(menu + L.menuDef_t.items);
        for (int i = 0; i < count; ++i)
        {
            uint item = z.U32(items + (uint)i * 4);
            uint name = z.U32(item + L.itemDef_s.window + L.windowDef_t.name);
            if (!itemName.StartsWith('*') &&
                (name == 0 || !string.Equals(itemName, z.CString(name), StringComparison.OrdinalIgnoreCase))) continue;
            itemFound = true;
            uint animation = z.U32(item + L.itemDef_s.animInfo);
            if (animation == 0) continue;
            int stateCount = z.I32(animation + L.UIAnimInfo.animStateCount);
            uint states = z.U32(animation + L.UIAnimInfo.animStates);
            for (int s = 0; s < stateCount; ++s)
            {
                uint state = z.U32(states + (uint)s * 4);
                uint stateString = z.U32(state + L.animParamsDef_t.name);
                if (stateString == 0 ||
                    !string.Equals(stateName, z.CString(stateString), StringComparison.OrdinalIgnoreCase)) continue;
                if (owner == null)
                    throw new HksTrapException(0x00433390,
                        $"Legacy UI animation owner required: menu '{menuName}', item '{itemName}', state '{stateName}', duration {milliseconds}ms");
                owner.Animate(item, state, milliseconds, systemTime);
                stateFound = true;
                break;
            }
        }
        if (stateFound) return;
        Print?.Invoke(itemFound
            ? $"Warning : ui_animate - item \"{itemName}\" in menu \"{menuName}\" does not contain a state named \"{stateName}\".\n"
            : $"Warning : ui_animate - menu \"{menuName}\" does not contain an item named \"{itemName}\".\n");
    }
}
