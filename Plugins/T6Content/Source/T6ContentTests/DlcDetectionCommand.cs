using Ferrite.Managed;
using T6.Content;
using T6.Content.FerriteUi;
using T6.Content.LuiCod;

internal static class DlcDetectionCommand
{
    sealed class MemoryDlcStore : IT6DlcUserStore
    {
        public string? Value;
        public string? Read() => Value;
        public bool Write(string list) { Value = list; return true; }
    }

    sealed class FakeIdentity : IT6LocalIdentity
    {
        public SignInState State => SignInState.SignedInOffline;
        public OnlineUserId? UserId => null;
        public string DisplayName => "Player";
    }

    public static int Run()
    {
        int failures = 0;
        void Check(bool condition, string label)
        {
            if (condition)
                return;
            ++failures;
            Console.Error.WriteLine("FAIL: " + label);
        }

        // 1. Null / empty / missing directory -> empty.
        Check(T6InstalledDlc.Probe(null).InstalledAppIds.Count == 0, "null install root has no DLC");
        Check(T6InstalledDlc.Probe("").InstalledAppIds.Count == 0, "empty install root has no DLC");
        string missing = Path.Combine(Path.GetTempPath(), "t6_dlc_missing_" + Guid.NewGuid().ToString("N"));
        Check(T6InstalledDlc.Probe(missing).InstalledAppIds.Count == 0, "missing directory has no DLC");

        string root = Path.Combine(Path.GetTempPath(), "t6_dlc_test_" + Guid.NewGuid().ToString("N"));
        string zoneAll = Path.Combine(root, "zone", "all");
        Directory.CreateDirectory(zoneAll);
        try
        {
            void Touch(string zone, int size = 16) => File.WriteAllBytes(Path.Combine(zoneAll, zone + ".ff"), new byte[size]);

            // 2. Base install only -> base app IDs true, all DLCs false.
            var baseOnly = T6InstalledDlc.Probe(root);
            Check(baseOnly.IsInstalled(T6InstalledDlc.AppIdMp), "base install reports MP app");
            Check(baseOnly.IsInstalled(T6InstalledDlc.AppIdZm), "base install reports ZM app");
            Check(!baseOnly.IsInstalled(T6InstalledDlc.AppIdDlc0Mp), "base install has no DLC0 MP");
            Check(!baseOnly.IsInstalled(T6InstalledDlc.AppIdDlc1Mp), "base install has no DLC1 MP");
            Check(!baseOnly.IsInstalled(T6InstalledDlc.AppIdSeasonPass), "base install has no Season Pass");

            // 3. Empty (0-byte) fastfile is rejected.
            Touch("mp_nuketown_2020", size: 0);
            Check(!T6InstalledDlc.Probe(root).IsInstalled(T6InstalledDlc.AppIdDlc0Mp), "0-byte mp_nuketown_2020.ff is rejected");

            // 4. Valid DLC0 MP + DLCZM0.
            Touch("mp_nuketown_2020");
            Touch("zm_nuked");
            var dlc0 = T6InstalledDlc.Probe(root);
            Check(dlc0.IsInstalled(T6InstalledDlc.AppIdDlc0Mp), "mp_nuketown_2020.ff detects DLC0 MP");
            Check(dlc0.IsInstalled(T6InstalledDlc.AppIdDlcZm0), "zm_nuked.ff detects DLCZM0");
            Check(!dlc0.IsInstalled(T6InstalledDlc.AppIdDlc1Mp), "DLC1 MP still absent");

            // 5. Partial DLC1 MP (3 of 4 maps) is rejected; all 4 maps detects DLC1 MP (not Season Pass).
            Touch("mp_downhill");
            Touch("mp_hydro");
            Touch("mp_mirage");
            Check(!T6InstalledDlc.Probe(root).IsInstalled(T6InstalledDlc.AppIdDlc1Mp), "partial DLC1 MP (3/4 maps) is rejected");
            Touch("mp_skate");
            var dlc1 = T6InstalledDlc.Probe(root);
            Check(dlc1.IsInstalled(T6InstalledDlc.AppIdDlc1Mp), "complete DLC1 MP (4/4 maps) is detected");
            Check(!dlc1.IsInstalled(T6InstalledDlc.AppIdSeasonPass), "DLC1 alone does not imply Season Pass");

            // 6. All 4 MP DLCs -> DLC1..4 AND Season Pass detected.
            foreach (string map in new[]
            {
                "mp_concert", "mp_magma", "mp_studio", "mp_vertigo",
                "mp_bridge", "mp_castaway", "mp_paintball", "mp_uplink",
                "mp_dig", "mp_frostbite", "mp_pod", "mp_takeoff",
            })
                Touch(map);
            var allMp = T6InstalledDlc.Probe(root);
            Check(allMp.IsInstalled(T6InstalledDlc.AppIdDlc1Mp), "all MP: DLC1");
            Check(allMp.IsInstalled(T6InstalledDlc.AppIdDlc2Mp), "all MP: DLC2");
            Check(allMp.IsInstalled(T6InstalledDlc.AppIdDlc3Mp), "all MP: DLC3");
            Check(allMp.IsInstalled(T6InstalledDlc.AppIdDlc4Mp), "all MP: DLC4");
            Check(allMp.IsInstalled(T6InstalledDlc.AppIdSeasonPass), "all 4 MP DLCs imply Season Pass");
            Check(!allMp.IsInstalled(T6InstalledDlc.AppIdDlc1Zm), "MP DLCs do not falsely report ZM DLC1");
            Check(!allMp.IsInstalled(T6InstalledDlc.AppIdDlc0Dd), "DLC0DD not reported without its load fastfile");

            // 7. T6PlatformSteamUser + LuiCodContent integration in MP and Zombies modes.
            var steamUser = new T6PlatformSteamUser(new FakeIdentity(), root);
            Check(steamUser.IsSubscribedApp(T6InstalledDlc.AppIdDlc1Mp) && steamUser.IsDlcInstalled(T6InstalledDlc.AppIdDlc1Mp),
                "T6PlatformSteamUser reports installed MP DLC1");
            Check(!steamUser.IsSubscribedApp(T6InstalledDlc.AppIdDlc1Zm), "T6PlatformSteamUser does not report absent ZM DLC1");

            var dvars = new Dvars();
            dvars.Dvar_RegisterInt("dedicated"u8, 0, 0, 2, 0, "");
            using (dvars.Enter())
            {
                var mpEngine = new LuiCodEngine { Dvars = dvars, SteamUser = steamUser, sessionModeState = 0 };
                using (mpEngine.Enter())
                {
                    LuiCodContent.Content_InitSlots();
                    LuiCodContent.Content_AddKnownPacks();
                    Check(LuiCodContent.Content_DoWeHaveContentPack(2), "MP registry: base game");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(4), "MP registry: dlc0");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x10), "MP registry: dlc1");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x20), "MP registry: dlc2");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x40), "MP registry: dlc3");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x80), "MP registry: dlc4");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x8000), "MP registry: seasonpass");
                    Check(!LuiCodContent.Content_DoWeHaveContentPack(0x1000), "MP registry: dlc0dd absent");
                    Check(!LuiCodContent.Content_DoWeHaveContentPack(8), "MP registry: dlczm0 not registered in MP");
                }

                // Add ZM DLC1 + DLC0DD and verify Zombies mode registration.
                Touch("zm_highrise");
                Touch("dlc0dd_load_mp");
                var zmSteamUser = new T6PlatformSteamUser(new FakeIdentity(), root);
                var zmEngine = new LuiCodEngine { Dvars = dvars, SteamUser = zmSteamUser, sessionModeState = 0x10 };
                using (zmEngine.Enter())
                {
                    LuiCodContent.Content_InitSlots();
                    LuiCodContent.Content_AddKnownPacks();
                    Check(LuiCodContent.Content_DoWeHaveContentPack(2), "ZM registry: base game");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(8), "ZM registry: dlczm0");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x10), "ZM registry: dlc1 (zm_highrise)");
                    Check(!LuiCodContent.Content_DoWeHaveContentPack(0x20), "ZM registry: dlc2 absent without zm_prison");
                    Check(!LuiCodContent.Content_DoWeHaveContentPack(4), "ZM registry: dlc0 not registered in ZM");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x1000), "ZM registry: dlc0dd detected");
                }
            }

            // 8. The DLC switch (T6DlcSwitch): a disabled pack is not owned, not installed, its map-pack bit and playlists follow.
            Check(T6DlcSwitch.Parse(null).Count == 0 && T6DlcSwitch.Parse("").Count == 0 && T6DlcSwitch.Parse("bogus").Count == 0, "switch: empty/unknown names disable nothing");
            var dlc1Off = T6DlcSwitch.Parse("DLC1");
            Check(dlc1Off.SetEquals([T6InstalledDlc.AppIdDlc1Mp, T6InstalledDlc.AppIdDlc1Zm]), "switch: dlc1 names the MP and ZM app ids");
            Check(T6DlcSwitch.FromArguments(["x", "--disable-dlc=dlc2,dlc3"]) == "dlc2,dlc3" && T6DlcSwitch.FromArguments(["--disable-dlc", "all"]) == "all" && T6DlcSwitch.FromArguments(["x"]) == null, "switch: launch argument");
            Check(T6DlcSwitch.ResolveList(["--disable-dlc=dlc4"]) == "dlc4", "switch: the argument wins");

            var allOn = T6InstalledDlc.Probe(root);
            var dlc1Probe = allOn.Without(dlc1Off);
            Check(!dlc1Probe.IsInstalled(T6InstalledDlc.AppIdDlc1Mp) && dlc1Probe.IsInstalled(T6InstalledDlc.AppIdDlc2Mp), "switch: only dlc1 is removed");
            Check(!dlc1Probe.IsInstalled(T6InstalledDlc.AppIdSeasonPass), "switch: disabling a map pack drops the implied Season Pass");
            Check(dlc1Probe.IsInstalled(T6InstalledDlc.AppIdMp) && dlc1Probe.IsInstalled(T6InstalledDlc.AppIdZm), "switch: base game stays");
            Check(ReferenceEquals(allOn.Without(T6DlcSwitch.Parse(null)), allOn), "switch: nothing disabled changes nothing");

            string baseRoot = Path.Combine(Path.GetTempPath(), "t6_dlc_base_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(baseRoot, "zone", "all"));
            try
            {
                var noDlcAccount = T6InstalledDlc.Probe(baseRoot);
                var allOff = allOn.Without(T6DlcSwitch.Parse("all"));
                Check(allOff.InstalledAppIds.SetEquals(noDlcAccount.InstalledAppIds), "switch: 'all' equals an install without any DLC");
            }
            finally
            {
                try { Directory.Delete(baseRoot, recursive: true); } catch { }
            }

            int MapPacks(string disabled, int mode)
            {
                var user = new T6PlatformSteamUser(new FakeIdentity(), root, T6DlcSwitch.Parse(disabled));
                var engine = new LuiCodEngine { Dvars = dvars, SteamUser = user, sessionModeState = mode };
                using (engine.Enter())
                {
                    LuiCodContent.Content_InitSlots();
                    LuiCodContent.Content_AddKnownPacks();
                    return LuiCodContent.Content_GetAvailableMapPackFlags();
                }
            }
            using (dvars.Enter())
            {
                int full = MapPacks("", 0);
                Check(full == 0xf6, $"switch: full MP account has 0xf6 map packs (got 0x{full:x})");
                Check(MapPacks("dlc1", 0) == (0xf6 & ~0x10), "switch: dlc1 disabled drops 0x10 from the map-pack flags");
                Check(MapPacks("dlc0,dlc4", 0) == (0xf6 & ~(0x04 | 0x80)), "switch: dlc0 and dlc4 disabled drop 0x04 and 0x80");
                Check(MapPacks("all", 0) == MapPacks("all", 0x10) && MapPacks("all", 0) == 2, "switch: 'all' leaves only the base map pack, in MP and ZM");

                var offUser = new T6PlatformSteamUser(new FakeIdentity(), root, T6DlcSwitch.Parse("dlc1"));
                var offEngine = new LuiCodEngine { Dvars = dvars, SteamUser = offUser, sessionModeState = 0 };
                using (offEngine.Enter())
                {
                    LuiCodContent.Content_InitSlots();
                    LuiCodContent.Content_AddKnownPacks();
                    Check(!LuiCodContent.Content_DoWeHaveContentPack(0x10), "switch: dlc1 registry slot not owned");
                    Check(LuiCodContent.Content_DoWeHaveContentPack(0x20), "switch: dlc2 still owned");
                    Check(!LuiCodContent.Content_IsIndexedContentPackEnabled(LuiCodEngine.Current, 3), "switch: dlc1 zones not loaded (indexed pack disabled)");
                    int available = LuiCodContent.Content_GetAvailablePackFlags();
                    Check((0x10 & ~available) != 0 && (0x20 & ~available) == 0, "switch: a playlist requiring dlc1 is missing its DLC (lock reason 9), dlc2 is not");
                    Check((LuiCodContent.Content_GetOwnedPackFlags() & 0x10) == 0, "switch: dlc1 not in the owned flags");
                    Check((0x10 & ~LuiCodContent.Content_GetAvailableMapPackFlags()) != 0, "switch: a host advertising dlc1 maps is refused by the map-pack filter (we lack the bit)");
                }
            }

            // 9. The player's own choice (the in-game DLC CONTENT screen): saved per user, argument > player > project.
            var previousStore = T6DlcSwitch.UserStore;
            var previousInstalled = T6DlcSwitch.InstalledForUi;
            try
            {
                var memory = new MemoryDlcStore();
                T6DlcSwitch.UserStore = memory;
                T6DlcSwitch.InstalledForUi = allOn;
                Check(T6DlcSwitch.ReadUserList() == null && T6DlcSwitch.ResolveList(["x"]) == "", "user choice: nothing saved -> the project setting (empty offline)");
                Check(T6DlcSwitch.UiPacks().Select(p => p.Name).SequenceEqual(new[] { "dlc0", "dlczm0", "dlc0dd", "seasonpass", "dlc1", "dlc2", "dlc3", "dlc4" }.Where(n => n != "dlc0dd" || allOn.IsInstalled(T6InstalledDlc.AppIdDlc0Dd))),
                    "user choice: the screen lists exactly the installed packs, catalog order");
                Check(T6DlcSwitch.UiPacks().All(p => p.Enabled), "user choice: all packs start enabled");
                T6DlcSwitch.InstalledForUi = T6InstalledDlc.Probe(Path.Combine(root, "missing"));
                Check(T6DlcSwitch.UiPacks().Count == 0, "user choice: an unknown install lists nothing");
                T6DlcSwitch.InstalledForUi = allOn;

                Check(T6DlcSwitch.SetPackEnabled("dlc3", false) && memory.Value == "dlc3", "user choice: turning dlc3 off saves 'dlc3'");
                Check(T6DlcSwitch.SetPackEnabled("DLC1", false) && memory.Value == "dlc1,dlc3", "user choice: saved in catalog order, case-insensitive");
                Check(T6DlcSwitch.SetPackEnabled("bogus", false) && memory.Value == "dlc1,dlc3", "user choice: an unknown pack name is ignored");
                Check(T6DlcSwitch.UiPacks().Where(p => !p.Enabled).Select(p => p.Name).SequenceEqual(new[] { "dlc1", "dlc3" }), "user choice: the screen shows the saved state");
                Check(T6DlcSwitch.ResolveForRun().SetEquals(T6DlcSwitch.Parse("dlc1,dlc3")) || Environment.GetCommandLineArgs().Any(a => a.StartsWith("--disable-dlc", StringComparison.OrdinalIgnoreCase)),
                    "user choice: the next start disables exactly the saved packs");
                Check(T6DlcSwitch.ResolveList(["x"]) == "dlc1,dlc3", "user choice: the saved list beats the project setting");
                Check(T6DlcSwitch.ResolveList(["--disable-dlc=dlc4"]) == "dlc4", "user choice: the launch argument beats the saved list");
                Check(T6DlcSwitch.ResolveList(["--disable-dlc="]) == "", "user choice: an empty launch argument (nothing disabled) still beats the saved list");
                Check(T6DlcSwitch.SetPackEnabled("dlc1", true) && T6DlcSwitch.SetPackEnabled("dlc3", true) && memory.Value == "", "user choice: turning everything on saves the empty list");
                Check(T6DlcSwitch.ReadUserList() == "" && T6DlcSwitch.ResolveList(["x"]) == "", "user choice: an empty saved list means nothing disabled (it overrides a project list)");
                Check(T6DlcSwitch.SaveUserDisabled(T6DlcSwitch.PackNames) && memory.Value == "dlc0,dlczm0,dlc0dd,seasonpass,dlc1,dlc2,dlc3,dlc4", "user choice: disable all saves every pack");
                Check(T6DlcSwitch.ParseNames("all").Count == T6DlcSwitch.PackNames.Count && T6DlcSwitch.ParseNames("dlc2, DLC4").SetEquals(new[] { "dlc2", "dlc4" }), "user choice: name parsing");
                T6DlcSwitch.UserStore = null;
                Check(!T6DlcSwitch.SetPackEnabled("dlc1", false) && T6DlcSwitch.ReadUserList() == null, "user choice: without a store nothing is saved and nothing breaks");
                Check(new T6UserSettingsDlcStore() is var engineStore && engineStore.Read() == null && !engineStore.Write("dlc1"), "user choice: the engine store is unavailable offline (reads null, refuses writes)");
            }
            finally
            {
                T6DlcSwitch.UserStore = previousStore;
                T6DlcSwitch.InstalledForUi = previousInstalled;
            }
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }

        if (failures == 0)
            Console.WriteLine("dlc-detection: OK");
        return failures == 0 ? 0 : 1;
    }
}
