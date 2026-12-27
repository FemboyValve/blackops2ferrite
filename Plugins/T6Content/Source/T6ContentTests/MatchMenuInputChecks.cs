using T6.Content.FerriteUi;
using T6.Content.Hks;
using T6.Content.LuiCod;

internal static class MatchMenuInputChecks
{
    internal static int Run(T6Client client)
    {
        using var scope = client.Enter();
        var engine = client.ClientEngine;
        var memory = client.Host.Memory;
        int passed = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Match menu input fixture: " + message);
            ++passed;
        }
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        uint top = Hks.L_top(vm), oldBase = memory.U32(vm + HL.lua_State.@base);
        int controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(0);
        uint state = LuiCod.LUI_CoD_ControllerInput(controller);
        byte oldLock = memory.U8(state);
        uint oldCatchers = engine.keyCatchers;
        var oldToggle = engine.ScoreboardToggle;
        var oldCg = engine.cgArray;
        int oldMenu = engine.currentMenuType;
        bool oldFrontend = LuiCod.LUI_CoD_isFrontend_desc;
        void Lock(bool locked)
        {
            Hks.L_settop(vm, top);
            memory.W32(vm + HL.lua_State.@base, top);
            Hks.hks_pushnumber(vm, controller);
            Hks.L_push(vm, HksObject.Bool(locked));
            HksNatives.Call(0x00971e20, vm);
        }
        try
        {
            // Exercise the registered command dispatcher, not a direct call to the body.
            int called = -1, calls = 0;
            engine.ScoreboardToggle = local => { called = local; ++calls; };
            engine.Cmd.Cbuf_ExecuteBuffer(0, controller, "cg_toggleScores ignored arguments"u8);
            Check(calls == 1 && called == 0, "source CG_ToggleScores_f dispatches local client 0 and ignores arguments");
            engine.Cmd.Cbuf_ExecuteBuffer(0, controller, "CG_TOGGLESCORES"u8);
            Check(calls == 2 && called == 0, "the command keeps source case-insensitive lookup");
            engine.ScoreboardToggle = oldToggle;
            engine.cgArray = new LuiCodCgame { time = 1234, ammoFadeTime = 77 };
            engine.currentMenuType = 3;
            engine.Cmd.Cbuf_ExecuteBuffer(0, controller, "cg_toggleScores"u8);
            Check(engine.currentMenuType == 3 && engine.cgArray.ammoFadeTime == 77,
                "the real owner preserves CG_ToggleScores no-next-snapshot gate");

            LuiCod.LUI_CoD_isFrontend_desc = false;
            memory.W8(state, 0);
            engine.keyCatchers = 8;
            Check(!client.GameplayInputOwned, "legacy scoreboard catcher alone does not acquire the source LUI lock");
            Lock(true);
            Check(client.GameplayInputOwned && (engine.keyCatchers & 0x10) != 0,
                "authored Engine.LockInput acquires controller lock and catcher");
            engine.keyCatchers = 8; // UI_SetActiveMenu(8) source Key_SetCatcher replaces the bitfield.
            Check(client.GameplayInputOwned,
                "a catcher replacement retains gameplay ownership through the controller lock byte");
            Lock(false);
            Check(!client.GameplayInputOwned && engine.keyCatchers == 8,
                "authored unlock releases controller ownership without erasing unrelated catcher 8");
            engine.keyCatchers = 0x10;
            Check(client.GameplayInputOwned, "catcher 0x10 independently owns gameplay when the controller byte is clear");
            engine.keyCatchers = 0;
            Check(!client.GameplayInputOwned, "both source owners clear before gameplay resumes");
        }
        finally
        {
            engine.ScoreboardToggle = oldToggle;
            engine.cgArray = oldCg;
            engine.currentMenuType = oldMenu;
            engine.keyCatchers = oldCatchers;
            memory.W8(state, oldLock);
            LuiCod.LUI_CoD_isFrontend_desc = oldFrontend;
            Hks.L_settop(vm, top);
            memory.W32(vm + HL.lua_State.@base, oldBase);
        }
        return passed;
    }

    // Drive the original retail Lua menus and native element ownership, including
    // a frame between press and release. Command-only fixtures cannot detect a
    // queued menu taking input ownership before the release arrives.
    internal static int RunAuthored(T6Client client, ref int time)
    {
        using var scope = client.Enter();
        var engine = client.ClientEngine;
        var memory = client.Host.Memory;
        var cg = engine.cgArray!;
        uint vm = T6.Content.Lui.Lui.LUI_luaVM;
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Authored match menu fixture: " + message);
            ++checks;
        }
        HksObject Get(HksObject obj, string field)
        {
            Hks.L_push(vm, obj);
            Hks.hks_getfield(vm, -1, System.Text.Encoding.ASCII.GetBytes(field));
            var result = Hks.getobj(Hks.L_top(vm) - 8);
            Hks.L_settop(vm, Hks.L_top(vm) - 16);
            return result;
        }
        HksObject Object(uint element)
        {
            T6.Content.Lui.Lui.LUI_PutElementOnTopOfStack(element, vm);
            var result = Hks.getobj(Hks.L_top(vm) - 8);
            Hks.L_settop(vm, Hks.L_top(vm) - 8);
            return result;
        }
        uint Element(HksObject obj)
        {
            Hks.L_push(vm, obj);
            uint result = T6.Content.Lui.Lui.LUI_ToElement(vm, -1);
            Hks.L_settop(vm, Hks.L_top(vm) - 8);
            return result;
        }
        string Text(HksObject obj)
        {
            Hks.L_push(vm, obj);
            uint ptr = Hks.hks_tolstring(vm, Hks.L_top(vm) - 8, out _);
            string result = ptr == 0 ? "" : System.Text.Encoding.ASCII.GetString(memory.CString(ptr));
            Hks.L_settop(vm, Hks.L_top(vm) - 8);
            return result;
        }
        var globals = Hks.getobj(vm + HL.lua_State.gt);
        string rootName = System.Text.Encoding.ASCII.GetString(memory.CString(LuiCod.LUI_CoD_GetRootNameForController(0)));
        uint root = Element(Get(Get(Get(globals, "LUI"), "roots"), rootName));
        uint Find(uint parent, string name)
        {
            if (Text(Get(Object(parent), "menuName")) == name) return parent;
            for (uint child = memory.U32(parent + HL.LUIElement.firstChild); child != 0;
                 child = memory.U32(child + HL.LUIElement.nextSibling))
            {
                uint found = Find(child, name);
                if (found != 0) return found;
            }
            return 0;
        }
        uint hud = Find(root, "HUD");
        Check(hud != 0, "original HUD is attached to the active root");
        uint scoreboard = Element(Get(Object(hud), "scoreBoard"));
        Check(scoreboard != 0, "original HUD owns its authored scoreboard");
        Check(!client.GameplayInputOwned && engine.keyCatchers == 0,
            "class selection and authoritative spawn close relinquish input before scores");
        var compassProbe = new LuiCodCgame();
        compassProbe.refdefVieworg[0] = 31; compassProbe.refdefVieworg[1] = 47;
        compassProbe.predictedPlayerState.origin[0] = 101;
        compassProbe.predictedPlayerState.origin[1] = 203;
        bool oldDemo = engine.demoPlaying;
        byte oldCameraInitialized = engine.demoCameraInitialized;
        int oldCameraMode = engine.demoCameraMode;
        try
        {
            engine.demoPlaying = false; engine.demoCameraInitialized = 1; engine.demoCameraMode = 1;
            Check(T6.Content.Lui.Lui.LUIX_CompassFullPlayerOrigin(compassProbe, engine) == new System.Numerics.Vector2(31, 47),
                "full-map ordinary player uses view origin despite inactive demo camera fields");
            engine.demoPlaying = true; engine.demoCameraInitialized = 0;
            Check(T6.Content.Lui.Lui.LUIX_CompassFullPlayerOrigin(compassProbe, engine) == new System.Numerics.Vector2(31, 47),
                "full-map uninitialized demo camera retains view origin");
            engine.demoCameraInitialized = 1;
            foreach (int mode in new[] { 1, 2 })
            {
                engine.demoCameraMode = mode;
                Check(T6.Content.Lui.Lui.LUIX_CompassFullPlayerOrigin(compassProbe, engine) == new System.Numerics.Vector2(101, 203),
                    $"full-map source demo camera mode {mode} projects player origin");
            }
            engine.demoCameraMode = 3;
            Check(T6.Content.Lui.Lui.LUIX_CompassFullPlayerOrigin(compassProbe, engine) == new System.Numerics.Vector2(31, 47),
                "other demo camera modes preserve full-map view origin");
            engine.demoPlaying = false; compassProbe.predictedPlayerState.otherFlags = 2;
            Check(T6.Content.Lui.Lui.LUIX_CompassFullPlayerOrigin(compassProbe, engine) == new System.Numerics.Vector2(101, 203),
                "third-person source otherFlags bit selects full-map player origin");
            compassProbe.predictedPlayerState.otherFlags = 0; compassProbe.predictedPlayerState.linkFlags = 4;
            Check(T6.Content.Lui.Lui.LUIX_CompassFullPlayerOrigin(compassProbe, engine) == new System.Numerics.Vector2(101, 203),
                "linked source flag selects full-map player origin");
        }
        finally
        {
            engine.demoPlaying = oldDemo; engine.demoCameraInitialized = oldCameraInitialized;
            engine.demoCameraMode = oldCameraMode;
        }
        byte[] oldObjective = cg.objectiveText;
        byte[] oldSettings = engine.GametypeSettings.s_currentGametypeSettings.ToArray();
        try
        {
            Check(engine.GametypeSettings.Com_GametypeSettings_SetUInt("scoreLimit"u8.ToArray(), 42),
                "actual gametype DDL admits scoreLimit for the description");
            cg.objectiveText = "Score &&1"u8.ToArray();
            var description = new LUI_CoD_OperandStack();
            LuiCodSeam.LUI_CoD_Seam_CallExpressionFunction(61 + 0x18, 0, 0, description);
            string converted = System.Text.Encoding.Latin1.GetString(description.stack[0].operands[0].@string.Bytes);
            Check(description.stack[0].operands[0].dataType == LuiCodExpDataType.VAL_STRING &&
                converted.Contains("42", StringComparison.Ordinal) && !converted.Contains("&&1", StringComparison.Ordinal),
                "actual scoreLimit converts the server's objective text in GametypeDescription");
            engine.GametypeSettings.Com_GametypeSettings_SetUInt("scoreLimit"u8.ToArray(), 0);
            cg.objectiveText = [0x15, .. "Objective literal"u8.ToArray()];
            description = new LUI_CoD_OperandStack();
            LuiCodSeam.LUI_CoD_Seam_CallExpressionFunction(61 + 0x18, 0, 0, description);
            Check(System.Text.Encoding.Latin1.GetString(description.stack[0].operands[0].@string.Bytes) == "Objective literal",
                "zero scoreLimit follows the source localized text-message literal path");
        }
        finally
        {
            cg.objectiveText = oldObjective;
            oldSettings.AsSpan().CopyTo(engine.GametypeSettings.s_currentGametypeSettings);
        }
        int[,] startupBindings = (int[,])engine.keyBindings.Clone();
        int scoresBinding = engine.KeyBindings.GetBindingForCmd("+scores"u8);
        int scoresKey = Enumerable.Range(1, 127).FirstOrDefault(k => engine.keyBindings[k, 0] == scoresBinding, -1);
        Check(scoresBinding > 0 && scoresKey > 0 && scoresKey < 128 && engine.keyBindings[scoresKey, 0] == scoresBinding,
            "actual startup configs supply a keyboard +scores binding without fixture mutation");
        Console.WriteLine($"authored startup scores binding={scoresBinding} key={scoresKey} name={System.Text.Encoding.Latin1.GetString(engine.KeyBindings.KeynumToString(scoresKey))}; players binding override=" +
            (engine.PlayersFiles.Read("bindings_mp.bdg") != null ? "present" : "absent (host memory players directory)"));
        var oldErrorSink = T6.Content.Lui.Lui.ErrorSink;
        var errors = new List<string>();
        T6.Content.Lui.Lui.ErrorSink = (context, error) =>
        {
            string report = context + ": " + error;
            errors.Add(report);
            Console.WriteLine("authored menu error: " + report);
        };
        try
        {
        client.Key(scoresKey, true);
        // CL_KeyEvent itself selects keyboard input. Query the source key
        // assignment after that real input, so its last-input filter agrees.
        Span<int> assigned = stackalloc int[2];
        int assignedCount = engine.KeyBindings.GetCommandAssignment(0, scoresBinding, assigned, 0, false);
        Check(assigned[..assignedCount].Contains(scoresKey), "source command assignment observes the actual held keyboard binding");
        for (int frame = 0; frame < 120 && memory.U32(scoreboard + HL.LUIElement.parent) == 0; ++frame)
            client.Frame(time += 33);
        Console.WriteLine($"authored scores press: showScores={cg.showScores}, menu={engine.currentMenuType}, catchers={engine.keyCatchers:x}, parent={memory.U32(scoreboard + HL.LUIElement.parent):x}, HUD={hud:x}");
        Check(cg.showScores == 1 && memory.U32(scoreboard + HL.LUIElement.parent) == hud,
            "held scores press attaches the authored scoreboard");
        client.Key(scoresKey, true);
        client.Frame(time += 33);
        Check(memory.U32(scoreboard + HL.LUIElement.parent) == hud,
            "repeat while held retains the same authored scoreboard");
        // UI_KeyEvent (0040b0cb): another key under the scoreboard catcher clears no key state (menu type 8), so
        // the held +scores key keeps the scoreboard up.
        client.Key('m', true);
        client.Key('m', false);
        client.Frame(time += 33);
        Check(cg.showScores == 1 && memory.U32(scoreboard + HL.LUIElement.parent) == hud,
            "another key while the scoreboard is held keeps the scoreboard");
        client.Key(scoresKey, false);
        for (int frame = 0; frame < 120 && memory.U32(scoreboard + HL.LUIElement.parent) != 0; ++frame)
            client.Frame(time += 33);
        Check(cg.showScores == 0 && memory.U32(scoreboard + HL.LUIElement.parent) == 0,
            "scores release detaches the authored scoreboard and clears showScores");
        Check(!client.GameplayInputOwned && engine.keyCatchers == 0,
            "scoreboard close relinquishes all owned input catchers");
        client.Key(0x1b, true);
        for (int frame = 0; frame < 120 && Find(root, "class") == 0; ++frame)
            client.Frame(time += 33);
        uint pause = Find(root, "class");
        Console.WriteLine($"authored pause press: menu={engine.currentMenuType}, catchers={engine.keyCatchers:x}, owned={client.GameplayInputOwned}, pause={pause:x}, script={System.Text.Encoding.ASCII.GetString(cg.scriptMainMenu)}, visibility={cg.serverVisibilityBits:x}, disabled={Get(Object(hud), "m_inputDisabled")}, opened=" + string.Join(",", Enumerable.Range(0, 16).Select(i => System.Text.Encoding.ASCII.GetString(memory.CString(T6.Content.Lui.Lui.LUI_openedMenuData(i) + HL.LUIOpenedMenuData.name)))));
        Check(pause != 0 && client.GameplayInputOwned,
            "Escape press opens the original pause popup and owns input");
        Check(Dvars.Dvar_GetInt(client.Host.Dvars.Dvar_FindVar("cl_paused"u8)) == 0,
            "live MP pause popup retains unpaused simulation semantics");
        client.Key(0x1b, true);
        client.Frame(time += 33);
        Check(Find(root, "class") == pause && client.GameplayInputOwned,
            "Escape repeat while held retains the same original pause popup without flicker");
        client.Key(0x1b, false);
        client.Frame(time += 33);
        Check(Find(root, "class") == pause,
            "Escape release retains the original pause popup");
        client.Key(0x1b, true);
        client.Key(0x1b, false);
        for (int frame = 0; frame < 120 && Find(root, "class") != 0; ++frame)
            client.Frame(time += 33);
        Check(Find(root, "class") == 0 && !client.GameplayInputOwned,
            "a new Escape press closes the original pause popup and relinquishes input");
        Check(errors.Count == 0, "authored menu construction and transitions produce no Lua errors");
        Check(Enumerable.Range(0, 256).All(k => startupBindings[k, 0] == engine.keyBindings[k, 0] && startupBindings[k, 1] == engine.keyBindings[k, 1]),
            "authored hold/repeat/release and Escape preserve every actual startup binding");
        return checks;
        }
        finally { T6.Content.Lui.Lui.ErrorSink = oldErrorSink; }
    }
}
