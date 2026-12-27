using System.Text;
using T6.Content;
using T6.Content.Hks;
using T6.Content.Loader;
using T6.Content.Lui;
using T6.Content.LuiCod;
using T6.Content.Ui;

// NOT RETAIL: the OPTIONS > DLC CONTENT screen (LuiCod/LuiCodDlcMenu.cs), run on the real decoded front end of both products
// with the scripted player (mouse / keys through the host's own input entry points; nothing on the desktop). The player's choice
// is kept in a file-backed store here (the game keeps it in the engine's per-user settings store).
internal static class DlcMenuCommand
{
    sealed class ProcessActions : ILuiCodHostActions
    {
        public byte[] GetModuleFileName() => "FerriteLauncher.exe"u8.ToArray();
        public void Shutdown() { }
        public void ShellExecuteOpen(byte[] url) { }
        public void ExitProcess(int code) { }
    }

    sealed class LevelHost : ILuiCodLevelHost
    {
        public void LoadLevel(string mapName) { }
    }

    /// <summary>The player's choice as a JSON file, like the per-user settings file.</summary>
    sealed class FileStore(string path) : IT6DlcUserStore
    {
        public int Writes;
        public string? Read()
        {
            if (!File.Exists(path))
                return null;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            return doc.RootElement.GetProperty(T6DlcSwitch.UserSettingKey).GetString();
        }

        public bool Write(string list)
        {
            ++Writes;
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { [T6DlcSwitch.UserSettingKey] = list }));
            return true;
        }
    }

    internal static int Run(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("usage: dlc-menu <install>");
            return 2;
        }
        string install = args[0], language = TestInstall.Language(install);
        int checks = 0;
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            ++checks;
        }

        string dir = Path.Combine(Path.GetTempPath(), "T6-dlc-menu", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "UserSettings.json");
        var store = new FileStore(file);
        var previousStore = T6DlcSwitch.UserStore;
        var previousInstalled = T6DlcSwitch.InstalledForUi;
        T6DlcSwitch.UserStore = store;
        T6DlcSwitch.InstalledForUi = T6InstalledDlc.Probe(install);
        try
        {
            var shown = T6DlcSwitch.UiPacks();
            Console.WriteLine("dlc-menu: installed packs: " + string.Join(", ", shown.Select(p => p.Name)));
            var preferences = new LuiCodMemoryPlayersFiles();
            foreach (var profile in new[] { T6ModeProfile.Multiplayer, T6ModeProfile.Zombies })
            {
                File.Delete(file);
                profile.ValidateInstallation(install, language);
                using var images = new T6ImageSource(install, language, profile);
                using var database = new XAssetDatabase(install, language, profile) { PackRegistry = images };
                database.LoadStartupZones();
                var assets = new T6UiAssets(database, images);
                assets.InitFontIconHandles();
                var sink = new LuiRenderRecordingSink();
                using var host = new LuiCodHost(assets, sink, T6Languages.Index(language), 1280, 720, profile, preferences);
                host.Engine.HostActions = new ProcessActions();
                host.Hardware = new T6SystemHardwareFacts(install, 1280, 720, false);
                host.LevelHost = new LevelHost();
                host.Engine.ServerCommands = host;
                host.SystemLinkAlways = true;
                host.Print = text => Console.WriteLine($"{profile.Mode}: {text.TrimEnd()}");
                var luaErrors = new List<string>();
                LuiCodCallReport.Reset();
                Lui.ErrorSink = (message, text) =>
                {
                    luaErrors.Add(message + ": " + text);
                    Console.WriteLine($"{profile.Mode} LUI ERROR: {message}: {text}");
                };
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

                string Localize(string name) => Encoding.UTF8.GetString(assets.SeGetStringFastFile(name) ??
                    throw new InvalidOperationException("Required menu localization is absent: " + name));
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
                    Check(session.Done && !session.Failed, "bounded scripted input completes: " + text.Replace('\n', ';'));
                }
                bool Visible(string text) => LuiCodScriptedSession.VisibleTexts(host).Any(e => e.Text.Equals(text, StringComparison.OrdinalIgnoreCase));
                bool HasMenu(string name)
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
                            if (id != 0 && Encoding.Latin1.GetString(host.Memory.CString(id)) == "Menu." + name)
                                return true;
                        }
                        finally { Hks.L_settop(lua, saved); }
                        for (uint child = host.Memory.U32(element + HL.LUIElement.firstChild); child != 0;
                            child = host.Memory.U32(child + HL.LUIElement.nextSibling))
                            if (Find(child)) return true;
                        return false;
                    }
                }

                string mode = profile.Mode.ToString();
                string switchText = Localize(profile.IsZombies ? "MENU_MULTIPLAYER_CAPS" : "MENU_ZOMBIE_CAPS");
                if (!Visible(switchText))
                    Script("key ENTER\nframes 4\n");
                Script($"click {Localize("MENU_OPTIONS_CAPS")}\nframes 8\n");
                Check(HasMenu("OptionsMenu"), mode + ": Options opens OptionsMenu");
                Script("dump\n");
                Check(Visible(LuiCodDlcMenu.ButtonText), mode + ": OPTIONS lists the DLC CONTENT entry");
                Script($"click {LuiCodDlcMenu.ButtonText}\nframes 8\ndump\n");
                Check(HasMenu(LuiCodDlcMenu.MenuName) && !HasMenu("OptionsMenu"), mode + ": the entry opens the DLC CONTENT screen");
                Check(Visible(LuiCodDlcMenu.TitleText) && Visible(LuiCodDlcMenu.NoteText), mode + ": title and restart note are shown");
                var texts = () => LuiCodScriptedSession.VisibleTexts(host).Select(e => e.Text).ToList();
                foreach (var pack in shown)
                    Check(texts().Any(t => t.Equals(pack.EnglishName, StringComparison.OrdinalIgnoreCase)), mode + ": pack row " + pack.EnglishName);
                Check(!texts().Any(t => t.Contains("DIGITAL", StringComparison.OrdinalIgnoreCase)) || shown.Any(p => p.Name == "dlc0dd"), mode + ": only installed packs are listed");
                int Count(string text) => texts().Count(t => t.Equals(text, StringComparison.OrdinalIgnoreCase));
                Check(Visible(LuiCodDlcMenu.DisableAllText) && Visible(LuiCodDlcMenu.EnableAllText), mode + ": Disable all / Enable all are shown");
                Check(Count("ON") == shown.Count && Count("OFF") == 0, mode + ": every pack starts ON");
                Check(store.Read() == null, mode + ": nothing is saved before the player changes something");

                // A mouse click on a pack's ON cycles it to OFF and saves it.
                int row = shown.ToList().FindIndex(p => p.Name == "dlc1") + 1;
                Script($"click ON#{row}\nframes 6\ndump\n");
                Check(Count("OFF") == 1 && Count("ON") == shown.Count - 1, mode + ": clicking a pack's selector turns it OFF");
                Check(store.Read() == "dlc1", mode + ": the choice is saved immediately (" + store.Read() + ")");
                Check(File.Exists(file) && File.ReadAllText(file).Contains("\"dlc1\""), mode + ": the per-user file holds the choice");

                // The keyboard does the same: focus a row, press the right arrow.
                Script("hover UPRISING\nkey RIGHTARROW\nframes 6\ndump\n");
                Check(Count("OFF") == 2 && store.Read() == "dlc1,dlc2", mode + ": the arrow key turns another pack OFF (" + store.Read() + ")");

                // Disable all / Enable all.
                Script($"click {LuiCodDlcMenu.DisableAllText}\nframes 6\ndump\n");
                Check(Count("OFF") == shown.Count && Count("ON") == 0, mode + ": DISABLE ALL turns every row OFF");
                Check(T6DlcSwitch.ParseNames(store.Read()).Count == T6DlcSwitch.PackNames.Count, mode + ": DISABLE ALL is saved (" + store.Read() + ")");
                Script($"click {LuiCodDlcMenu.EnableAllText}\nframes 6\ndump\n");
                Check(Count("ON") == shown.Count && Count("OFF") == 0 && store.Read() == "", mode + ": ENABLE ALL turns every row ON and saves the empty list");

                // Leaving and coming back shows the saved state.
                Script($"click ON#{row}\nframes 6\n");
                Check(store.Read() == "dlc1", mode + ": dlc1 OFF again");
                Script("key ESCAPE\nframes 8\n");
                Check(HasMenu("OptionsMenu") && !HasMenu(LuiCodDlcMenu.MenuName), mode + ": Back returns to OPTIONS");
                Script($"click {LuiCodDlcMenu.ButtonText}\nframes 8\n");
                Check(HasMenu(LuiCodDlcMenu.MenuName) && Count("OFF") == 1, mode + ": reopening the screen shows the saved choice");
                Script("key ESCAPE\nframes 8\nkey ESCAPE\nframes 8\n");
                Check(host.ValidateFrontendIdentity() && !HasMenu("OptionsMenu"), mode + ": Back from OPTIONS restores the main menu");
                Check(luaErrors.Count == 0, mode + ": no Lua errors in the whole walk");
                Check(LuiCodHost.TrapReport.Count == 0, mode + ": no traps");
            }
            Console.WriteLine($"dlc-menu: {checks} checks passed (real front end, scripted input; recording sink only)");
            return 0;
        }
        finally
        {
            T6DlcSwitch.UserStore = previousStore;
            T6DlcSwitch.InstalledForUi = previousInstalled;
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }
}
