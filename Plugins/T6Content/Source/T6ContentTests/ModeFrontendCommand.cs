using System.Text;
using T6.Content;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

// Real decoded frontends and VM owners, serialized through their full close.
// Recording render commands establishes UI integration, not GPU visual acceptance.
internal static class ModeFrontendCommand
{
    sealed class ProcessActions : ILuiCodHostActions
    {
        internal int Calls;
        public byte[] GetModuleFileName() => "FerriteLauncher.exe"u8.ToArray();
        public void Shutdown() => ++Calls;
        public void ShellExecuteOpen(byte[] url) => ++Calls;
        public void ExitProcess(int code) => ++Calls;
    }

    sealed class LevelHost : ILuiCodLevelHost
    {
        internal int Launches;
        public void LoadLevel(string mapName) => ++Launches;
    }

    internal static int Run(string[] args)
    {
        if (args.Length is < 1 or > 2 || (args.Length == 2 &&
            (!int.TryParse(args[1], out int requestedCycles) || requestedCycles is < 1 or > 10)))
        {
            Console.Error.WriteLine("usage: mode-frontend <install> [cycles:1..10]");
            return 2;
        }
        int cycles = args.Length == 2 ? int.Parse(args[1]) : 1;
        string install = args[0], language = TestInstall.Language(install);
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            ++checks;
        }
        var preferences = new LuiCodMemoryPlayersFiles();
        LuiCodHost? previousHost = null;
        for (int step = 0; step <= cycles * 2; ++step)
        {
            var profile = step % 2 == 0 ? T6ModeProfile.Multiplayer : T6ModeProfile.Zombies;
            Check(Lui.Assets is null && Lui.Engine is null && Lui.RenderHost is null &&
                Lui.RenderSink is null && LuiCod.DB_IsZoneTypeLoaded is null,
                "every replacement begins with detached source seams");
            profile.ValidateInstallation(install, language);
            using var images = new T6ImageSource(install, language, profile);
            using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
            database.LoadStartupZones();
            var assets = new T6UiAssets(database, images);
            assets.InitFontIconHandles();
            var sink = new LuiRenderRecordingSink();
            using var host = new LuiCodHost(assets, sink, T6Languages.Index(language), 1280, 720,
                profile, preferences);
            var process = new ProcessActions();
            var levels = new LevelHost();
            host.Engine.HostActions = process;
            host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, false);
            host.LevelHost = levels;
            host.Engine.ServerCommands = host;
            host.SystemLinkAlways = true;
            host.Print = text => Console.WriteLine($"{profile.Mode}: {text.TrimEnd()}");
            var requests = new List<(T6ProductMode Mode, int Controller)>();
            host.RequestFrontendMode = (mode, controller) => requests.Add((mode, controller));
            var luaErrors = new List<string>();
            LuiCodCallReport.Reset();
            Lui.ErrorSink = (message, text) =>
            {
                string error = message + ": " + text;
                luaErrors.Add(error);
                Console.WriteLine($"{profile.Mode} LUI ERROR: {error}");
            };
            if (previousHost is not null)
            {
                previousHost.Dispose();
                Check(ReferenceEquals(Lui.Assets, host) && ReferenceEquals(Lui.RenderSink, sink),
                    "idempotent old-owner disposal cannot detach replacement seams");
                Check(!ReferenceEquals(previousHost.Memory, host.Memory) &&
                    !ReferenceEquals(previousHost.Engine, host.Engine), "each product has fresh VM and session owners");
            }
            bool overlapRejected = false;
            try { using var overlap = new LuiCodHost(assets, sink, profile: profile); }
            catch (InvalidOperationException) { overlapRejected = true; }
            Check(overlapRejected && ReferenceEquals(Lui.Assets, host),
                "second live UI host is rejected before mutating current owner");

            host.ComInit();
            host.PrepareFrontEnd();
            database.LoadFrontEnd();
            host.Init(frontEnd: true);
            host.SetActiveMenu(1);
            int time = 1000;
            for (int frame = 0; frame < 8; ++frame)
            {
                sink.Clear();
                host.ComFrame(time += 16);
                host.RunFrame(time);
            }
            using (host.Enter())
            {
                Check(host.ValidateFrontendIdentity(), "plugin readiness validates the actual named MainMenu and product residency");
                Check(host.IsRunning && LuiCod.LUI_CoD_rootActive(0) &&
                    Lui.LUI_GetRootElement(Lui.LUI_luaVM, "UIRootFull"u8) != 0,
                    "actual retail root is alive after fresh frontend boot");
                Check(sink.Count(LuiRenderCommandKind.DrawUIQuads) > 0,
                    "actual frontend emits menu render commands");
                Check(((host.Engine.sessionModeState & 0x10) != 0) == profile.IsZombies,
                    "product projection is installed before Lua boot");
                uint lua = Lui.LUI_luaVM;
                int top = Hks.hks_gettop(lua);
                try
                {
                    Hks.hks_getfield(lua, Hks.HKS_GLOBALSINDEX, "CoD"u8);
                    Hks.hks_getfield(lua, -1, "isZombie"u8);
                    Check((Hks.hks_toboolean(lua, -1) != 0) == profile.IsZombies,
                        "real Lua CoD.isZombie agrees with product identity");
                }
                finally { Hks.hks_settop(lua, top); }
                Check(assets.FindRawFile("ui_mp/" + profile.NotificationModule.ToLowerInvariant().Replace('.', '/') + ".lua") is not null,
                    "mode-specific notification module is resident");
            }
            string Localize(string name) => Encoding.UTF8.GetString(assets.SeGetStringFastFile(name) ??
                throw new InvalidOperationException("Required menu localization is absent: " + name));
            string switchText = Localize(profile.IsZombies ? "MENU_MULTIPLAYER_CAPS" : "MENU_ZOMBIE_CAPS");
            string yes = Localize("MENU_YES_CAPS"), no = Localize("MENU_NO_CAPS");
            void Script(string text)
            {
                var session = new LuiCodScriptedSession(text, Console.WriteLine);
                for (int frame = 0; frame < 600 && !session.Done; ++frame)
                {
                    session.Tick(host, time += 50);
                    sink.Clear();
                    host.ComFrame(time);
                    host.RunFrame(time);
                }
                if (!session.Done || session.Failed)
                    ReportNavigation();
                Check(session.Done && !session.Failed, "bounded real mouse/menu script completes");
            }
            // Some startup policies display the title prompt before MainMenu.
            // Advance only when the actual switch button is not already visible.
            if (!LuiCodScriptedSession.VisibleTexts(host).Any(e => e.Text.Equals(switchText, StringComparison.OrdinalIgnoreCase)))
                Script("key ENTER\nframes 4\n");
            if (profile.IsZombies)
            {
                string options = Localize("MENU_OPTIONS_CAPS");
                Script($"click {options}\nframes 8\n");
                Check(HasMenu("OptionsMenu"), "authored Zombies Options opens OptionsMenu");
                foreach (var category in new[] { ("MENU_SETTINGS_CAPS", "OptionsSettingsMenu"), ("MENU_CONTROLS_CAPS", "OptionsControlsMenu") })
                {
                    Script($"click {Localize(category.Item1)}\nframes 8\ndump\n");
                    Check(HasMenu(category.Item2), "authored Zombies Options opens " + category.Item2);
                    if (category.Item2 == "OptionsSettingsMenu")
                    {
                        foreach (var tab in new[] {
                            ("MENU_ADVANCED_CAPS", "MENU_TEXTURE_QUALITY_CAPS"),
                            ("MENU_SOUND_CAPS", "MENU_MASTER_VOLUME_CAPS"),
                            ("MENU_VOICECHAT_CAPS", "PLATFORM_VOICECHAT_RECORD_LEVEL"),
                            ("MENU_GRAPHICS_CAPS", "PLATFORM_VIDEO_MODE_CAPS") })
                        {
                            Script($"click {Localize(tab.Item1)}\nframes 8\nuntil text {Localize(tab.Item2)} 2000\n");
                            Check(HasMenu(category.Item2) && sink.Count(LuiRenderCommandKind.DrawUIQuads) > 0,
                                "authored Zombies Settings tab constructs and renders " + tab.Item1);
                        }
                    }
                    else
                    {
                        foreach (var tab in new[] {
                            ("MENU_MOVE_CAPS", "MENU_FORWARD_CAPS"),
                            ("MENU_COMBAT_CAPS", "MENU_ATTACK_CAPS"),
                            ("MENU_INTERACT_CAPS", "MENU_USE_CAPS"),
                            ("MENU_LOOK_CAPS", "MENU_LEAN_LEFT_CAPS") })
                            Script($"click {Localize(tab.Item1)}\nframes 8\nuntil text {Localize(tab.Item2)} 2000\n");
                        int reboundKey = LuiCodKeys.Key_StringToKeynum("J"u8);
                        int leanBinding;
                        int defaultKey;
                        using (host.Enter())
                        {
                            leanBinding = LuiCodKeys.Key_GetBindingForCmd("+leanleft"u8);
                            defaultKey = Enumerable.Range(0, 256).First(key => host.Engine.keyBindings[key, 0] == leanBinding);
                        }
                        Script($"hover {Localize("MENU_LEAN_LEFT_CAPS")}\nkey ENTER\nframes 4\nuntil text {Localize("MENU_BIND_KEY_PENDING")} 2000\nkey J\nframes 4\ndump\n");
                        using (host.Enter())
                            Check(host.Engine.keyBindings[reboundKey, 0] == leanBinding,
                                "authored Controls rebind captures J for primary lean-left binding");
                        Script("click Reset to Default\nframes 4\n");
                        Script($"until text {yes} 2000\nclick {yes}\nframes 8\ndump\n");
                        using (host.Enter())
                            Check(host.Engine.keyBindings[reboundKey, 0] == 0 && host.Engine.keyBindings[reboundKey, 1] == 0 &&
                                host.Engine.keyBindings[defaultKey, 0] == leanBinding,
                                "authored Controls Reset YES restores default lean-left and clears custom J binding");
                        Check(LuiCodHost.TrapReport.Count == 0, "Controls reset executes native defaults without traps");
                    }
                    Script("key ESCAPE\nframes 8\n");
                    Check(HasMenu("OptionsMenu") && !HasMenu(category.Item2),
                        "Options category Back restores OptionsMenu");
                }
                Script("key ESCAPE\nframes 8\n");
                Check(host.ValidateFrontendIdentity() && !HasMenu("OptionsMenu"),
                    "Zombies Options Back restores MainMenu");
                Check(luaErrors.Count == 0, "Zombies Options categories produce no Lua errors");
                string systemLink = Localize("PLATFORM_SYSTEM_LINK_CAPS");
                string createGame = Localize("MENU_CREATE_GAME_CAPS");
                // Authored globe MoveToCenter completes its animation stages
                // before map selection enables input and chooses the first map.
                Script($"until text {systemLink} 2000\nclick {systemLink}\nuntil text {createGame} 2000\nclick {createGame}\nframes 40\ndump\n");
                for (int frame = 0; frame < 200 && !MenuInputEnabled("SelectMapZM"); ++frame)
                {
                    sink.Clear();
                    host.ComFrame(time += 50);
                    host.RunFrame(time);
                }
                ReportNavigation();
                Check(luaErrors.Count == 0, "Zombies System Link map construction produces no Lua errors");
                Check(MenuInputEnabled("SelectMapZM"), "authored Zombies globe finishes and enables map selection input");
                using (host.Enter())
                {
                    Check(HasMenu("SelectMapZM"),
                        "authored Zombies System Link Create Game opens SelectMapZM");
                    Check(sink.Count(LuiRenderCommandKind.DrawUIQuads) > 0,
                        "Zombies map selection emits render commands");
                    Check((host.Engine.sessionModeState & 2) != 0 &&
                        (host.Engine.sessionModeState & 4) == 0,
                        "authored Zombies local route selects system link without online session identity");
                }
                Check(levels.Launches == 0 && host.ConnectionState == 0,
                    "map selection does not launch gameplay");
                Script("dump\nkey ENTER\nframes 40\ndump\n");
                Check(HasMenu("SelectStartLocZM"), "authored first available Zombies map opens SelectStartLocZM");
                for (int frame = 0; frame < 200 && !MenuInputEnabled("SelectStartLocZM"); ++frame)
                {
                    sink.Clear();
                    host.ComFrame(time += 50);
                    host.RunFrame(time);
                }
                Check(MenuInputEnabled("SelectStartLocZM"), "authored start-location selection enables input");
                Script("key ENTER\nframes 8\ndump\nkey ENTER\nframes 16\ndump\n");
                ReportNavigation();
                Check(HasMenu("PrivateLocalGameLobby"),
                    "authored start-location and gamemode selections open Zombies PrivateLocalGameLobby");
                if (HasMenu("SelectDifficultyLevelZM"))
                {
                    Script($"click {Localize("MENU_OK_CAPS")}\nframes 8\n");
                    Check(!HasMenu("SelectDifficultyLevelZM"), "authored first-host difficulty popup closes through OK");
                }
                Check(LuiCodScriptedSession.VisibleTexts(host).Any(element => element.Text == "ORIGINAL"),
                    "mounted English Zombies lobby exposes its authored ORIGINAL difficulty row");
                using (host.Enter())
                {
                    byte[] Selected(string name) => Dvars.Dvar_GetString(host.Dvars.Dvar_FindVar(name)).ToArray();
                    byte[] map = Selected("ui_mapname"), start = Selected("ui_zm_mapstartlocation"), mode = Selected("ui_gametype");
                    Console.WriteLine($"  SELECTED map={Encoding.Latin1.GetString(map)} start={Encoding.Latin1.GetString(start)} mode={Encoding.Latin1.GetString(mode)}");
                    Check(map.AsSpan().SequenceEqual("zm_transit"u8), "first available authored map selection retains zm_transit");
                    var location = host.Engine.ZombieStartLocations.FirstOrDefault(entry =>
                        entry.Map.AsSpan().SequenceEqual(map) && entry.Reference.AsSpan().SequenceEqual(start));
                    Check(location is not null && location.GameModes.Any(entry => entry.Reference.AsSpan().SequenceEqual(mode) && entry.Name.Length > 0),
                        "selected start-location and gamemode match the real Zombies catalog and retain their authored names");
                    Check((host.Engine.sessionModeState & 0x12) == 0x12 && (host.Engine.sessionModeState & 4) == 0,
                        "Zombies lobby retains product and system-link session ownership");
                }
                using (host.Enter())
                    foreach (uint party in new[] { LuiCodParty.g_lobbyData, LuiCodParty.g_partyData })
                        Console.WriteLine($"  PARTY {party:x8}: inParty={host.Memory.I32(party + 0x958c)} active={host.Memory.I32(party + 0x9590)} host={host.Memory.I32(party + 0x9584)} members={LuiCodParty.Party_CountMembersEvenIfInactive(party)}");
                Script("key ESCAPE\nframes 8\ndump\n");
                if (HasMenu("PrivateLocalGameLobby"))
                    Script($"until text {yes} 2000\nclick {yes}\nframes 8\n");
                Script($"until text {switchText} 2000\n");
                Check(host.ValidateFrontendIdentity() && !HasMenu("SelectMapZM"),
                    "Zombies map-selection Back restores MainMenu and closes SelectMapZM");
                Check(LuiCodHost.TrapReport.Count == 0,
                    "authored Zombies System Link and Back execute without native traps");
                string joinGame = Localize("MENU_JOIN_GAME_CAPS");
                Script($"click {systemLink}\nuntil text {joinGame} 2000\nframes 8\nclick {joinGame}\nframes 16\ndump\n");
                ReportNavigation();
                Check(HasMenu("ServerBrowser") && host.Engine.clsNumLocalServers == 0,
                    "authored Zombies Join Game opens the actual empty PC ServerBrowser");
                Script("key ESCAPE\nframes 8\n");
                Check(host.ValidateFrontendIdentity() && !HasMenu("ServerBrowser"),
                    "ServerBrowser Back restores MainMenu");
                for (int frame = 0; frame < 200 && !MenuInputEnabled("MainMenu"); ++frame)
                {
                    sink.Clear();
                    host.ComFrame(time += 50);
                    host.RunFrame(time);
                }
                Check(MenuInputEnabled("MainMenu"), "authored browser Back completes and restores MainMenu input");
                if (LuiCodScriptedSession.VisibleTexts(host).Any(element =>
                    element.Text.Equals(joinGame, StringComparison.OrdinalIgnoreCase)))
                    Script("click Back\nframes 8\ndump\n");
                Check(!host.Engine.steamUserLoggedOn, "offline test host has no logged-on Steam user");
                string online = Localize("PLATFORM_XBOXLIVE_INSTR");
                string offline = Localize("PLATFORM_STEAM_OFFLINE");
                HasMenu("MainMenu", dump: true);
                HasMenu("*", dump: true);
                Script($"hover {online}\nframes 8\nkey ENTER\nframes 16\nuntil text {offline} 2000\ndump\nkey ESCAPE\nframes 8\n");
                Check(host.ValidateFrontendIdentity() && host.Engine.liveConnectionState != 10,
                    "authored Zombies ONLINE offline error Back restores MainMenu without authenticated service state");
                Check(luaErrors.Count == 0 && LuiCodHost.TrapReport.Count == 0,
                    "Zombies browser and offline ONLINE traversal produce no errors or native traps");
            }
            Script($"until text {switchText} 2000\nclick {switchText}\nuntil text {no} 2000\nclick {no}\nframes 4\n");
            Check(requests.Count == 0 && host.ValidateFrontendIdentity(),
                "retail switch popup cancellation submits no intent and preserves source MainMenu");
            Script($"click {switchText}\nuntil text {yes} 2000\nhover {yes}\nframes 1\n");
            // Confirm through the real popup with Enter still held when retirement
            // begins, matching the platform event timing of an interactive switch.
            host.KeyEvent(13, true);
            host.ComFrame(time += 16);
            host.RunFrame(time);
            Check(requests.Count == 1 && requests[0].Mode ==
                (profile.IsZombies ? T6ProductMode.Multiplayer : T6ProductMode.Zombies),
                "real menu button and accepted confirmation execute the registered in-process switch command");
            Check(process.Calls == 0 && !host.Engine.startProcessFlag_02b6dcb8,
                "switch command never requests process launch, exit or shutdown");
            if (profile.IsZombies)
            {
                using (host.Enter()) host.Engine.Cmd.Cbuf_AddText(0, "map mp_raid\n"u8.ToArray());
                host.ComFrame(time += 16);
                Check(levels.Launches == 0 && host.ConnectionState == 0,
                    "Zombies gameplay capability gate cannot enter MP travel");
            }
            host.Engine.bindingsModified = true;
            host.Quiesce();
            host.KeyEvent(13, false);
            Check(preferences.Read(profile.BindingFile) is { Length: > 0 },
                "dirty bindings save under source product filename before retirement");
            byte[]? hardware = preferences.Read(profile.HardwareProfileFile);
            Check((!profile.IsZombies && hardware is null) || (hardware is { Length: 0x1000 } &&
                LuiCodDdl.DDL_ReadHeader(hardware).version ==
                LuiCodDdl.DDL_ReadHeader(host.Engine.HardwareProfile.buffer).version),
                "retired product saves its hardware file with the current mounted DDL header version");
            Check(host.CommandBuffer.Count == 0, "quiescing clears pending source command notifications");
            // Full close requires this host's actual seam ownership. Simulate a
            // displaced asset seam; the close must reject before damaging its
            // other owned seams, and remain retryable once ownership is restored.
            var ownedAssets = Lui.Assets;
            bool failedClose = false;
            try { Lui.Assets = null; host.Dispose(); }
            catch (InvalidOperationException) { failedClose = true; }
            finally { Lui.Assets = ownedAssets; }
            Check(failedClose && ReferenceEquals(Lui.Engine, host) && ReferenceEquals(Lui.RenderHost, host) &&
                host.RequestFrontendMode is not null, "failed close retains live source ownership and callbacks");
            bool failedReplacement = false;
            try { using var replacement = new LuiCodHost(assets, sink, profile: profile); }
            catch (InvalidOperationException) { failedReplacement = true; }
            Check(failedReplacement && assets.FindRawFile("ui_mp/t6/mainmenu.lua") is not null,
                "failed close blocks replacement while the source database remains usable");
            // Generic application/gameplay shutdown must still close a demo or
            // connected client; safe frontend admission belongs to Quiesce.
            host.Engine.demoPlaying = true;
            host.Dispose();
            using (host.Enter())
                Check(!host.IsRunning && Lui.LUI_luaVM == 0, "full close destroys source Lua state");
            Check(Lui.Assets is null && Lui.Engine is null && Lui.RenderHost is null &&
                Lui.RenderSink is null && LuiCod.DB_IsZoneTypeLoaded is null,
                "full close detaches every database-backed global frontend seam");
            Check(host.RequestFrontendMode is null && host.LevelHost is null && host.Engine.CbufAddText is null,
                "full close releases callbacks retaining source resources");
            previousHost = host;
            Lui.ErrorSink = null;
            Console.WriteLine($"mode-frontend: retired {profile.Mode}, step {step + 1}/{cycles * 2 + 1}");

            void ReportNavigation()
            {
                Console.WriteLine($"{profile.Mode} navigation: {luaErrors.Count} Lua errors");
                HasMenu("SelectMapZM", dump: true);
                Console.WriteLine($"  maps {host.Engine.uiMapCount}, session 0x{host.Engine.sessionModeState:x}, game 0x{host.Engine.gameModeState:x}");
                foreach (var map in host.Engine.uiMapList.Take(host.Engine.uiMapCount))
                    Console.WriteLine($"  MAP {Encoding.Latin1.GetString(map.mapLoadName).TrimEnd('\0')} pack {map.mapPack}");
                foreach (var (name, count) in LuiCodHost.CallReport)
                    Console.WriteLine($"  CALL {name} x{count}");
                foreach (var (name, count) in LuiCodHost.TrapReport)
                    Console.WriteLine($"  TRAP {name} x{count}");
            }

            bool MenuInputEnabled(string name)
            {
                bool enabled = false;
                HasMenu(name, visit: element =>
                {
                    uint lua = Lui.LUI_luaVM, saved = Hks.L_top(lua);
                    try
                    {
                        Lui.LUI_PutElementOnTopOfStack(element, lua);
                        Hks.hks_getfield(lua, -1, "m_inputDisabled"u8);
                        enabled = Hks.hks_toboolean(lua, -1) == 0;
                    }
                    finally { Hks.L_settop(lua, saved); }
                });
                return enabled;
            }

            bool HasMenu(string name, bool dump = false, Action<uint>? visit = null)
            {
                using var scope = host.Enter();
                uint lua = Lui.LUI_luaVM;
                uint root = Lui.LUI_GetRootElement(lua, "UIRootFull"u8);
                return root != 0 && Find(root);

                bool Find(uint element)
                {
                    uint saved = Hks.L_top(lua);
                    try
                    {
                        Lui.LUI_PutElementOnTopOfStack(element, lua);
                        Hks.hks_getfield(lua, -1, "id"u8);
                        uint id = Hks.hks_tolstring(lua, Hks.L_top(lua) - 8, out _);
                        if (dump && name == "*" && id != 0)
                        {
                            string text = Encoding.Latin1.GetString(host.Memory.CString(id));
                            if (text.StartsWith("Menu.", StringComparison.Ordinal))
                                Console.WriteLine("  ATTACHED " + text);
                        }
                        if (id != 0 && Encoding.Latin1.GetString(host.Memory.CString(id)) == "Menu." + name)
                        {
                            visit?.Invoke(element);
                            if (dump)
                            {
                                Hks.hks_settop(lua, Hks.hks_gettop(lua) - 1);
                                foreach (string field in new[] { "mapCount", "currentMapIndex", "m_inputDisabled", "mapInfos", "gameGlobe" })
                                {
                                    Hks.hks_getfield(lua, -1, Encoding.ASCII.GetBytes(field));
                                    var obj = Hks.getobj(Hks.L_top(lua) - 8);
                                    uint type = obj.t & 0xf;
                                    string value = type == Hks.HKS_TBOOLEAN ? (Hks.hks_toboolean(lua, -1) != 0).ToString() :
                                        type == Hks.HKS_TNUMBER ? obj.n.ToString() : "type " + type;
                                    Console.WriteLine($"  MENU {name}.{field} = {value}");
                                    Hks.hks_settop(lua, Hks.hks_gettop(lua) - 1);
                                }
                            }
                            return true;
                        }
                    }
                    finally { Hks.L_settop(lua, saved); }
                    for (uint child = host.Memory.U32(element + HL.LUIElement.firstChild); child != 0;
                        child = host.Memory.U32(child + HL.LUIElement.nextSibling))
                        if (Find(child)) return true;
                    return false;
                }
            }
        }
        Check(preferences.Read(T6ModeProfile.Multiplayer.BindingFile) is not null &&
            preferences.Read(T6ModeProfile.Zombies.BindingFile) is not null,
            "both modes retain independent binding files across serial reconstruction");
        Console.WriteLine($"mode-frontend: {checks} real resource/VM checks passed; recording sink only");
        return 0;
    }
}
