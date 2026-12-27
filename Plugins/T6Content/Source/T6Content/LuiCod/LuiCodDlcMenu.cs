using System.Text;
using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// NOT RETAIL: the DLC CONTENT screen. Retail has no way to switch a content pack off; this port adds one, so a player who owns
// all the map packs can still play the base game (or any subset). The screen is reached from the front end's OPTIONS menu
// (Multiplayer and Zombies alike), lists the packs the install has with an ON / OFF selector each, and saves the choice per
// user (T6DlcSwitch.SetPackEnabled -> the engine's per-user settings store). Packs load at boot, so a change takes effect on the
// next start of the game (no zone is unloaded live).
//
// How it is built: the retail LUI scripts are precompiled bytecode (the port has no Lua compiler), so the screen is made by
// calling the retail Lua widgets from C# through the VM API, exactly as the retail menus call them:
//   * CoD.Options.AddOptionCategories (ui/t6/options.lua; the OPTIONS menu's button list) is wrapped: the original runs untouched,
//     the ButtonList it creates is caught, and one more button (the retail addButton + setActionEventName + a registered event
//     handler, like "open_settings") is added. Nothing of the retail Lua is changed otherwise.
//   * LUI.createMenu.DlcContentMenu is added: CoD.Menu.New + addTitle + CoD.ButtonList + addLeftRightSelector (the retail
//     ON / OFF selector of the Settings tabs, ui_mp/t6/menus/livestream.lua) + addButton, with the retail back handling.
// The retail raw files on disk are not modified. Only the front end installs it (the in-game pause menu is not touched).
// ============================================================================
internal static class LuiCodDlcMenu
{
    const uint AddrWrapAddCategories = 0x0fe50010;
    const uint AddrCaptureNew = 0x0fe50011;
    const uint AddrOpenHandler = 0x0fe50012;
    const uint AddrCreateMenu = 0x0fe50013;
    const uint AddrBackHandler = 0x0fe50014;
    const uint AddrChoiceCallback = 0x0fe50015;
    const uint AddrDisableAll = 0x0fe50016;
    const uint AddrEnableAll = 0x0fe50017;

    /// <summary>The menu's name (LUI.createMenu key).</summary>
    public const string MenuName = "DlcContentMenu";
    /// <summary>The OPTIONS menu event the new button raises.</summary>
    public const string OpenEvent = "open_dlc_content";
    const string StateField = "T6DlcState";   // a field of CoD.Options (the VM refuses new globals)

    // The screen's own wording (not retail strings).
    public const string TitleText = "DLC CONTENT";
    public const string ButtonText = "DLC CONTENT";
    public const string NoteText = "CHANGES APPLY AFTER A RESTART";
    public const string ArgumentNoteText = "--disable-dlc OVERRIDES THIS RUN";
    public const string NoPacksText = "NO DLC PACKS FOUND";
    public const string DisableAllText = "DISABLE ALL DLC";
    public const string EnableAllText = "ENABLE ALL DLC";

    static bool s_registered;

    /// <summary>Installs the Options entry and the menu into the live front-end Lua VM (after T6.main is loaded). Idempotent per VM.</summary>
    public static void Install(uint L)
    {
        try
        {
            RegisterNatives();
            uint top = L_top(L);
            try
            {
                if (!IsFunction(L, "CoD", "Options", "AddOptionCategories") || !IsTable(L, "LUI", "createMenu"))
                {
                    LuiCodSeam.Print($"T6 DLC menu: not installed (AddOptionCategories type {PathType(L, ["CoD", "Options", "AddOptionCategories"])}, createMenu type {PathType(L, ["LUI", "createMenu"])})\n");
                    return;
                }
                if (IsTable(L, "CoD", "Options", StateField))
                    return;
                GetPath(L, "CoD", "Options");
                hks_createtable(L, 0, 4);
                hks_setfield(L, -2, Encoding.ASCII.GetBytes(StateField));
                L_settop(L, L_top(L) - 8);

                GetPath(L, "CoD", "Options", "AddOptionCategories");
                SetStateFromTop(L, "origAdd");
                SetPathFromClosure(L, AddrWrapAddCategories, "LuiCodDlcMenu.WrapAddCategories", "CoD", "Options", "AddOptionCategories");
                SetPathFromClosure(L, AddrCreateMenu, "LuiCodDlcMenu.CreateMenu", "LUI", "createMenu", MenuName);
            }
            finally
            {
                L_settop(L, top);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LuiCodSeam.Print("T6 DLC menu: install failed: " + e.Message + "\n");
        }
    }

    static void RegisterNatives()
    {
        if (s_registered)
            return;
        s_registered = true;
        HksNatives.Register(AddrWrapAddCategories, WrapAddCategories, "T6DlcWrapAddCategories");
        HksNatives.Register(AddrCaptureNew, CaptureButtonListNew, "T6DlcCaptureNew");
        HksNatives.Register(AddrOpenHandler, OpenHandler, "T6DlcOpenHandler");
        HksNatives.Register(AddrCreateMenu, CreateMenu, "T6DlcCreateMenu");
        HksNatives.Register(AddrBackHandler, BackHandler, "T6DlcBackHandler");
        HksNatives.Register(AddrChoiceCallback, ChoiceCallback, "T6DlcChoiceCallback");
        HksNatives.Register(AddrDisableAll, DisableAll, "T6DlcDisableAll");
        HksNatives.Register(AddrEnableAll, EnableAll, "T6DlcEnableAll");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Lua bodies
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>CoD.Options.AddOptionCategories(menu): the retail function, then the DLC CONTENT button on the list it built.</summary>
    static int WrapAddCategories(uint L)
    {
        int n = hks_gettop(L);
        // Catch the ButtonList the retail function creates.
        GetPath(L, "CoD", "ButtonList");
        int buttonList = hks_gettop(L);
        hks_getfield(L, buttonList, "new"u8);
        SetStateFromTop(L, "origNew");
        PushNil(L);
        SetState(L, "list");
        PushCFunction(L, AddrCaptureNew, "LuiCodDlcMenu.CaptureNew");
        hks_setfield(L, buttonList, "new"u8);
        try
        {
            GetState(L, "origAdd");
            for (int i = 1; i <= n; ++i)
                hks_pushvalue(L, i);
            PCall(L, n, 0, "AddOptionCategories");
        }
        finally
        {
            GetState(L, "origNew");
            hks_setfield(L, buttonList, "new"u8);
        }
        try
        {
            GetState(L, "list");
            int list = hks_gettop(L);
            if (hks_lua_type(L, list) != (int)HKS_TNIL && !IsInGame(L))
                AddOpenButton(L, 1, list);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            LuiCodSeam.Print("T6 DLC menu: adding the button failed: " + e.Message + "\n");
        }
        return 0;
    }

    /// <summary>The replacement of CoD.ButtonList.new while the OPTIONS list is built: the original, remembering the first list.</summary>
    static int CaptureButtonListNew(uint L)
    {
        int n = hks_gettop(L);
        GetState(L, "origNew");
        for (int i = 1; i <= n; ++i)
            hks_pushvalue(L, i);
        if (!PCall(L, n, 1, "ButtonList.new"))
        {
            PushNil(L);
            return 1;
        }
        GetState(L, "list");
        bool have = hks_lua_type(L, -1) != (int)HKS_TNIL;
        L_settop(L, L_top(L) - 8);
        if (!have)
        {
            hks_pushvalue(L, -1);
            SetState(L, "list");
        }
        return 1;
    }

    static void AddOpenButton(uint L, int menu, int list)
    {
        if (!Method(L, list, "addButton", 1, 1, () => PushString(L, ButtonText)))
            return;
        int button = hks_gettop(L);
        Method(L, button, "setActionEventName", 0, 1, () => PushString(L, OpenEvent));
        Method(L, menu, "registerEventHandler", 0, 2, () =>
        {
            PushString(L, OpenEvent);
            PushCFunction(L, AddrOpenHandler, "LuiCodDlcMenu.OpenHandler");
        });
    }

    /// <summary>The "open_dlc_content" handler (self = the OPTIONS menu, event): like CoD.Options.OpenSettings.</summary>
    static int OpenHandler(uint L)
    {
        if (!Method(L, 1, "getParent", 1, 0, null))
            return 0;
        bool hasParent = hks_toboolean(L, -1) != 0;
        L_settop(L, L_top(L) - 8);
        if (!hasParent)
            return 0;
        Method(L, 1, "saveState", 0, 0, null);
        Method(L, 1, "openMenu", 0, 2, () =>
        {
            PushString(L, MenuName);
            PushField(L, 2, "controller");
        });
        Method(L, 1, "close", 0, 0, null);
        return 0;
    }

    /// <summary>The "button_prompt_back" handler: back to the OPTIONS menu (setPreviousMenu).</summary>
    static int BackHandler(uint L)
    {
        Method(L, 1, "goBack", 0, 1, () => PushField(L, 2, "controller"));
        return 0;
    }

    /// <summary>LUI.createMenu.DlcContentMenu(controller).</summary>
    static int CreateMenu(uint L)
    {
        GetPath(L, "CoD", "Menu", "New");
        PushString(L, MenuName);
        if (!PCall(L, 1, 1, "CoD.Menu.New"))
            return 0;
        int menu = hks_gettop(L);
        Method(L, menu, "addTitle", 0, 2, () =>
        {
            PushString(L, TitleText);
            GetPath(L, "LUI", "Alignment", "Center");
        });
        Method(L, menu, "setPreviousMenu", 0, 1, () => PushString(L, "OptionsMenu"));
        Method(L, menu, "addSelectButton", 0, 0, null);
        Method(L, menu, "addBackButton", 0, 0, null);
        Method(L, menu, "registerEventHandler", 0, 2, () =>
        {
            PushString(L, "button_prompt_back");
            PushCFunction(L, AddrBackHandler, "LuiCodDlcMenu.BackHandler");
        });
        Method(L, menu, "registerEventHandler", 0, 2, () =>
        {
            PushString(L, "dlc_disable_all");
            PushCFunction(L, AddrDisableAll, "LuiCodDlcMenu.DisableAll");
        });
        Method(L, menu, "registerEventHandler", 0, 2, () =>
        {
            PushString(L, "dlc_enable_all");
            PushCFunction(L, AddrEnableAll, "LuiCodDlcMenu.EnableAll");
        });

        // The button list, placed like the retail Options categories list.
        GetPath(L, "CoD", "ButtonList", "new");
        if (!PCall(L, 0, 1, "CoD.ButtonList.new"))
            return 0;
        int list = hks_gettop(L);
        double width = GetNumber(L, 300, "CoD", "ButtonList", "DefaultWidth");
        double titleHeight = GetNumber(L, 60, "CoD", "Menu", "TitleHeight");
        Method(L, list, "setLeftRight", 0, 4, () =>
        {
            hks_pushboolean(L, 1);
            hks_pushboolean(L, 0);
            hks_pushnumber(L, 0f);
            hks_pushnumber(L, (float)width);
        });
        Method(L, list, "setTopBottom", 0, 4, () =>
        {
            hks_pushboolean(L, 1);
            hks_pushboolean(L, 1);
            hks_pushnumber(L, (float)(titleHeight + 10));
            hks_pushnumber(L, 0f);
        });
        Method(L, menu, "addElement", 0, 1, () => hks_pushvalue(L, list));

        // The selector table the "all" handlers walk.
        hks_createtable(L, 0, 8);
        SetState(L, "selectors");

        var packs = T6DlcSwitch.UiPacks();
        if (packs.Count == 0)
        {
            AddText(L, list, NoPacksText);
        }
        else
        {
            AddText(L, list, T6DlcSwitch.ArgumentOverrides ? ArgumentNoteText : NoteText);
            int first = 0;
            foreach (var pack in packs)
            {
                byte[] label = PackLabel(pack);
                hks_pushlstring(L, label);
                hks_pushnumber(L, pack.Enabled ? 1f : 0f);
                int selector = AddSelector(L, list);
                if (selector == 0)
                    continue;
                if (first == 0)
                    first = selector;
                AddChoice(L, selector, "MENU_OFF_CAPS", "OFF", pack.Name, 0);
                AddChoice(L, selector, "MENU_ON_CAPS", "ON", pack.Name, 1);
                GetState(L, "selectors");
                hks_pushvalue(L, selector);
                hks_setfield(L, -2, Encoding.ASCII.GetBytes(pack.Name));
                L_settop(L, L_top(L) - 8);
            }
            AddActionButton(L, list, DisableAllText, "dlc_disable_all");
            AddActionButton(L, list, EnableAllText, "dlc_enable_all");
            if (first != 0)
            {
                GetPath(L, "CoD", "useController");
                bool useController = hks_toboolean(L, -1) != 0;
                L_settop(L, L_top(L) - 8);
                if (useController)
                    Method(L, first, "processEvent", 0, 1, () =>
                    {
                        hks_createtable(L, 0, 1);
                        PushString(L, "gain_focus");
                        hks_setfield(L, -2, "name"u8);
                    });
            }
        }
        // Return the menu.
        hks_pushvalue(L, menu);
        return 1;
    }

    /// <summary>Pushes the retail label of a pack (the content-pack registry's string, e.g. MENU_DLC1_MAPS), else the English name; the bytes are the retail ones.</summary>
    static byte[] PackLabel(T6DlcSwitch.UiPack pack)
    {
        byte[]? loc = pack.LocalizeKey.Length == 0 ? null : LuiCodEngine.CurrentOrNull?.Assets?.SeGetStringFastFile(pack.LocalizeKey);
        return loc is { Length: > 0 } && Encoding.Latin1.GetString(loc) != pack.LocalizeKey ? ToUpperAscii(loc) : Encoding.UTF8.GetBytes(pack.EnglishName.ToUpperInvariant());
    }

    static byte[] ToUpperAscii(byte[] bytes)
    {
        var copy = (byte[])bytes.Clone();
        for (int i = 0; i < copy.Length; ++i)
            if (copy[i] is >= (byte)'a' and <= (byte)'z')
                copy[i] -= 32;
        return copy;
    }

    /// <summary>list:addLeftRightSelector(label, value) with the arguments on the stack; leaves the selector on top and returns its index (0 on failure).</summary>
    static int AddSelector(uint L, int list)
    {
        // The label and value are already pushed; Method pushes function + self below them, so reorder via a helper call.
        int value = hks_gettop(L);
        int label = value - 1;
        hks_getfield(L, list, "addLeftRightSelector"u8);
        hks_pushvalue(L, list);
        hks_pushvalue(L, label);
        hks_pushvalue(L, value);
        if (!PCall(L, 3, 1, "addLeftRightSelector"))
            return 0;
        return hks_gettop(L);
    }

    static void AddChoice(uint L, int selector, string key, string fallback, string pack, int value)
    {
        Method(L, selector, "addChoice", 0, 3, () =>
        {
            byte[]? loc = LuiCodEngine.CurrentOrNull?.Assets?.SeGetStringFastFile(key);
            hks_pushlstring(L, loc is { Length: > 0 } ? loc : Encoding.ASCII.GetBytes(fallback));
            PushCFunction(L, AddrChoiceCallback, "LuiCodDlcMenu.ChoiceCallback");
            hks_createtable(L, 0, 2);
            hks_pushnumber(L, value);
            hks_setfield(L, -2, "value"u8);
            PushString(L, pack);
            hks_setfield(L, -2, "pack"u8);
        });
    }

    /// <summary>A static text row in the list, styled like a retail button label (CoD.ButtonList.addText creates an unstyled UIText that draws nothing).</summary>
    static void AddText(uint L, int list, string text)
    {
        GetPath(L, "LUI", "UIText", "new");
        hks_createtable(L, 0, 6);
        foreach (string channel in new[] { "r", "g", "b" })
        {
            GetPath(L, "CoD", "ButtonTextColor", channel);
            hks_setfield(L, -2, Encoding.ASCII.GetBytes(channel switch { "r" => "red", "g" => "green", _ => "blue" }));
        }
        hks_pushnumber(L, 1f);
        hks_setfield(L, -2, "alpha"u8);
        GetPath(L, "CoD", "CoD9Button", "Font");
        hks_setfield(L, -2, "font"u8);
        GetPath(L, "LUI", "Alignment", "Left");
        hks_setfield(L, -2, "alignment"u8);
        if (!PCall(L, 1, 1, "UIText.new"))
            return;
        int label = hks_gettop(L);
        double height = GetNumber(L, 30, "CoD", "CoD9Button", "Height");
        Method(L, label, "setLeftRight", 0, 4, () =>
        {
            hks_pushboolean(L, 1);
            hks_pushboolean(L, 1);
            hks_pushnumber(L, 0f);
            hks_pushnumber(L, 0f);
        });
        Method(L, label, "setTopBottom", 0, 4, () =>
        {
            hks_pushboolean(L, 1);
            hks_pushboolean(L, 0);
            hks_pushnumber(L, 0f);
            hks_pushnumber(L, (float)height);
        });
        Method(L, label, "setText", 0, 1, () => PushString(L, text));
        GetPath(L, "CoD", "CoD9Button", "SetupTextElement");
        hks_pushvalue(L, label);
        PCall(L, 1, 0, "SetupTextElement");
        Method(L, list, "addElement", 0, 1, () => hks_pushvalue(L, label));
    }

    static void AddActionButton(uint L, int list, string text, string eventName)
    {
        if (!Method(L, list, "addButton", 1, 1, () => PushString(L, text)))
            return;
        int button = hks_gettop(L);
        Method(L, button, "setActionEventName", 0, 1, () => PushString(L, eventName));
    }

    /// <summary>The choice callback of every selector row: callback(params, userRequested). Only a player's own change is saved.</summary>
    static int ChoiceCallback(uint L)
    {
        if (hks_gettop(L) < 2 || hks_toboolean(L, 2) == 0)
            return 0;
        hks_getfield(L, 1, "pack"u8);
        string? pack = Str(L, -1);
        hks_getfield(L, 1, "value"u8);
        float value = hks_tonumber_obj(L, ObjAddr(L, -1));
        L_settop(L, L_top(L) - 16);
        if (pack != null)
            T6DlcSwitch.SetPackEnabled(pack, value != 0f);
        return 0;
    }

    static int DisableAll(uint L) => SetAll(L, enabled: false);

    static int EnableAll(uint L) => SetAll(L, enabled: true);

    static int SetAll(uint L, bool enabled)
    {
        T6DlcSwitch.SaveUserDisabled(enabled ? [] : T6DlcSwitch.PackNames);
        GetState(L, "selectors");
        if (hks_lua_type(L, -1) != (int)HKS_TTABLE)
            return 0;
        int selectors = hks_gettop(L);
        foreach (var pack in T6DlcSwitch.UiPacks())
        {
            hks_getfield(L, selectors, Encoding.ASCII.GetBytes(pack.Name));
            int selector = hks_gettop(L);
            if (hks_lua_type(L, selector) != (int)HKS_TNIL)
                Method(L, selector, "setChoice", 0, 1, () => hks_pushnumber(L, enabled ? 1f : 0f));
            L_settop(L, L_top(L) - 8);
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // VM helpers
    // ---------------------------------------------------------------------------------------------------------------

    static uint ObjAddr(uint L, int idx) =>
        idx > 0 ? M.U32(L + HL.lua_State.@base) + (uint)((idx - 1) * 8) : L_top(L) + (uint)(idx * 8);

    static int Abs(uint L, int idx) => idx > 0 ? idx : hks_gettop(L) + idx + 1;

    static void PushNil(uint L) => hks_pushnil(L);

    static void PushString(uint L, string text) => hks_pushlstring(L, Encoding.UTF8.GetBytes(text));

    static void PushCFunction(uint L, uint address, string name) =>
        hks_pushcclosure(L, address, 0, Encoding.ASCII.GetBytes("( lua_CFunction )" + name), 0);

    static void PushField(uint L, int obj, string key)
    {
        hks_getfield(L, obj, Encoding.ASCII.GetBytes(key));
    }

    static string? Str(uint L, int idx)
    {
        uint address = hks_tolstring(L, ObjAddr(L, idx), out uint len);
        return address == 0 ? null : Encoding.UTF8.GetString(M.Bytes(address, (int)len));
    }

    /// <summary>Pushes the value at the global path (nil when a link is not a table).</summary>
    static void GetPath(uint L, params string[] path)
    {
        hks_getfield(L, HKS_GLOBALSINDEX, Encoding.ASCII.GetBytes(path[0]));
        for (int i = 1; i < path.Length; ++i)
        {
            if (hks_lua_type(L, -1) != (int)HKS_TTABLE)
            {
                L_settop(L, L_top(L) - 8);
                hks_pushnil(L);
                return;
            }
            hks_getfield(L, -1, Encoding.ASCII.GetBytes(path[i]));
            hks_remove(L, -2);
        }
    }

    static bool IsTable(uint L, params string[] path) => PathType(L, path) == (int)HKS_TTABLE;

    static bool IsFunction(uint L, params string[] path)
    {
        int type = PathType(L, path);
        return type == (int)HKS_TFUNCTION || type == (int)HKS_TCFUNCTION || type == (int)HKS_TIFUNCTION;
    }

    static int PathType(uint L, string[] path)
    {
        GetPath(L, path);
        int type = hks_lua_type(L, -1);
        L_settop(L, L_top(L) - 8);
        return type;
    }

    static double GetNumber(uint L, double fallback, params string[] path)
    {
        GetPath(L, path);
        double value = hks_lua_type(L, -1) == (int)HKS_TNUMBER ? hks_tonumber_obj(L, ObjAddr(L, -1)) : fallback;
        L_settop(L, L_top(L) - 8);
        return value;
    }

    /// <summary>Pops the top value into CoD.Options.T6DlcState.&lt;key&gt;.</summary>
    static void SetStateFromTop(uint L, string key) => SetState(L, key);

    static void SetState(uint L, string key)
    {
        GetPath(L, "CoD", "Options", StateField);
        hks_pushvalue(L, -2);
        hks_setfield(L, -2, Encoding.ASCII.GetBytes(key));
        L_settop(L, L_top(L) - 16);
    }

    static void GetState(uint L, string key)
    {
        GetPath(L, "CoD", "Options", StateField);
        hks_getfield(L, -1, Encoding.ASCII.GetBytes(key));
        hks_remove(L, -2);
    }

    /// <summary>path[0].path[1]...path[n] = a C closure.</summary>
    static void SetPathFromClosure(uint L, uint address, string name, params string[] path)
    {
        GetPath(L, path[..^1]);
        PushCFunction(L, address, name);
        hks_setfield(L, -2, Encoding.ASCII.GetBytes(path[^1]));
        L_settop(L, L_top(L) - 8);
    }

    static bool IsInGame(uint L)
    {
        GetPath(L, "UIExpression", "IsInGame");
        if (hks_lua_type(L, -1) is not ((int)HKS_TFUNCTION or (int)HKS_TCFUNCTION or (int)HKS_TIFUNCTION))
        {
            L_settop(L, L_top(L) - 8);
            return false;
        }
        bool inGame = PCall(L, 0, 1, "IsInGame") && (hks_lua_type(L, -1) == (int)HKS_TNUMBER ? hks_tonumber_obj(L, ObjAddr(L, -1)) != 0f : hks_toboolean(L, -1) != 0);
        L_settop(L, L_top(L) - 8);
        return inGame;
    }

    /// <summary>obj:name(args...) with obj at an absolute (or relative) stack index; the results stay on the stack.</summary>
    static bool Method(uint L, int obj, string name, int nresults, int nargs, Action? pushArgs)
    {
        int index = Abs(L, obj);
        hks_getfield(L, index, Encoding.ASCII.GetBytes(name));
        hks_pushvalue(L, index);
        pushArgs?.Invoke();
        return PCall(L, 1 + nargs, nresults, name);
    }

    static bool PCall(uint L, int nargs, int nresults, string what)
    {
        if (hksi_lua_pcall(L, nargs, nresults, 0) == 0)
            return true;
        string detail = "";
        try
        {
            uint text = hks_tolstring(L, L_top(L) - 8, out uint len);
            if (text != 0)
                detail = ": " + Encoding.Latin1.GetString(M.Bytes(text, (int)len));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
        }
        L_settop(L, L_top(L) - 8);
        LuiCodSeam.Print($"T6 DLC menu: {what} failed{detail}\n");
        return false;
    }
}
