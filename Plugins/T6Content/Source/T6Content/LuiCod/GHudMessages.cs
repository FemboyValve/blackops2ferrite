using System.Text;
using T6.Content.Hks;
using T6.Content.Loader;

namespace T6.Content.LuiCod;

// ============================================================================
// G4: the console's game-message windows (con.messageBuffer[lcn].gamemsgWindows[4], t6mp 011bdffc + 0x2ba4 * lcn, 0x34
// each) as the server command handlers feed them. LuiCodElementGameMessages.cs holds the line counts the HUD element
// reads.
// ============================================================================
internal sealed partial class LuiCodCgameHudState
{
    // ===== t6mp 00639d00: Con_ClearNotify(localClientNum) =====
    // For each of the four windows: the line state words +0x24 / +0x28 / +0x2c / +0x30 are zeroed (+0x2c is the
    // active line count the game-message element reads).
    void ClearGameMessageWindows(int localClientNum)
    {
        _ = localClientNum;
        Array.Clear(engine_.gameMessageWindowActiveLines);
        foreach (var window in engine_.gameMessageWindows) window.Clear();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The chat / game-message server commands (CG_DeployServerCommand 007d0950). Each translates its first argument with the
    // localizer (CG_TranslateMessage = 004066b0, the message type names below) and hands the text to the console's message
    // buffer. Game messages own translated text in bounded managed windows and are font-wrapped at draw time.
    // The chat ring 007cfc60 remains an explicit unsupported path.
    // ---------------------------------------------------------------------------------------------------------------

    byte[] TranslateCommandMessage(int localClientNum, ReadOnlySpan<byte> typeName)
    {
        var buffer = new byte[0x100];
        engine_.hudDraw.CG_TranslateMessage(localClientNum, args_.Cmd_Argv(1), typeName, buffer);
        return buffer;
    }

    void AddFilteredGameMessage(int localClientNum, string channelFilter, byte[] text, int durationSeconds, int flags, int time)
    {
        for (int window = 0; window < 4; ++window)
        {
            var filterVar = Dvars.Current.Dvar_FindVar(Encoding.ASCII.GetBytes($"con_gameMsgWindow{window}Filter"));
            if (filterVar == null) continue;
            string filter = Encoding.Latin1.GetString(Dvars.Dvar_GetString(filterVar)).TrimEnd('\0');
            if (filter.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(channelFilter))
                engine_.AddGameMessage(localClientNum, window, text, durationSeconds, flags, time);
        }
    }

    // ')' 007d09dd: the announcement message: console channel 3 ("boldgame", window 1 by default), with argv[2]
    // (atoi) as the extra duration word when present (54a6c0 -> CL_ConsolePrint channel 3, flags 0x186).
    void CG_AnnouncementMessage(int localClientNum)
    {
        byte[] text = TranslateCommandMessage(localClientNum, "announcement message"u8);
        int extra = args_.Cmd_Argc() > 2 ? LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(2))) : 0;
        AddFilteredGameMessage(localClientNum, "boldgame", text, extra, 0x186, latest_?.serverTime ?? engine_.cgArray?.time ?? 0);
    }

    // '<' 007d0b33: the bold game message: console channel 3 ("boldgame", window 1 by default; 54a6c0 with extra 0).
    void CG_BoldGameMessage(int localClientNum)
    {
        byte[] text = TranslateCommandMessage(localClientNum, "bold game message"u8);
        AddFilteredGameMessage(localClientNum, "boldgame", text, 0, 0x186, latest_?.serverTime ?? engine_.cgArray?.time ?? 0);
    }

    // ';' 007d0afa and 'O' 007d0a61: the game message ("gamenotify", window 0 by default; 5bab70, flags 0x1c7). 'O'
    // first plays the team-order sound when argv[2] is "TO" and the controller mask 02560890 has bit 0 or 6
    // (5b44c0, sound 5b0810): the sound path is the sound lane's, a trap.
    void CG_GameMessage(int localClientNum, bool checkTeamOrder)
    {
        if (checkTeamOrder && args_.Cmd_Argc() > 2 && LuiCodSeam.I_stricmp(args_.Cmd_Argv(2), "TO"u8) == 0)
            throw new HksTrapException(0x007d0a85, "server command 'O' with argv[2] == \"TO\": the controller mask 02560890 test and the sound 005b0810 are not transcribed");
        byte[] text = TranslateCommandMessage(localClientNum, "game message"u8);
        AddFilteredGameMessage(localClientNum, "gamenotify", text, 0, 0x1c7, latest_?.serverTime ?? engine_.cgArray?.time ?? 0);
    }

    // t6mp 007cfff0 / source_part84.cpp:1529, and LocalSoundStop 004965c0.
    void CG_LocalSound(int localClientNum, bool stop)
    {
        if (args_.Cmd_Argc() != 2)
        {
            LuiCodSeam.Print(stop ? "ERROR: LocalSoundStop(), should be called with 2 arguments.\n" :
                $"ERROR: LocalSound() called with {args_.Cmd_Argc()} args (should be 2)\n");
            if (!stop)
            {
                LuiCodSeam.Print("CL_DumpReliableCommands:\n");
                for (int i = 0; i < serverCommands_.Count; ++i)
                    LuiCodSeam.Print($"{gamestateCommandSequence_ + i + 1}: {Encoding.Latin1.GetString(serverCommands_[i])}\n");
            }
            return;
        }
        uint id = unchecked((uint)LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1))));
        if (stop && id == 0) return;
        var snapshot = engine_.cgArray?.nextSnap ?? throw new HksTrapException(0x007cfff0, "LocalSound requires nextSnap.");
        engine_.EmitLocalSound(new(localClientNum, snapshot.ps.clientNum, id, stop));
    }

    // '+' 007d0b6e / 'j' 007d0bb2: the (team) chat message: localized as "chat message" / "team chat message", copied (0x80),
    // the 0x19 colour-escape characters stripped (007cfde0), then added to the chat ring (007cfc60).
    void CG_ChatMessage(int localClientNum, bool team)
    {
        LuiCStr localized = LuiCodParty.SEH_LocalizeTextMessage(LuiCStr.Copy(args_.Cmd_Argv(1)), team ? "team chat message"u8 : "chat message"u8, 0);
        ReadOnlySpan<byte> source = localized.IsNull ? default : localized.Bytes;
        var line = new List<byte>();
        foreach (byte b in source[..Math.Min(source.Length, 0x7f)])
        {
            if (b != 0x19)
                line.Add(b);
        }
        throw new HksTrapException(0x007cfc60, $"chat ring add \"{Encoding.Latin1.GetString([.. line])}\" (lcn {localClientNum}): the chat ring is not transcribed");
    }

    // '?' 007d0df6: CG_MenuShowNotify(lcn, atoi(argv[1])) 005548c0: per notify type a rate limit on cg.time (cg+0x6986c .. +0x69888)
    // and the legacy menu notify00601110 (name lookup008a15a0 ->006eaf70; window visibility flag4).
    void CG_MenuShowNotify(int localClientNum)
    {
        int type = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
        engine_.MenuShowNotify(localClientNum, type);
    }
}

internal sealed partial class LuiCodCgame
{
    public int healthFadeTime, ammoFadeTime, stanceFadeTime, offhandFadeTime;
    public int scoreFadeTime, sprintFadeTime, vehicleControlsFadeTime;
}

// Numeric alias hashes from LocalSound/LocalSoundStop are not UI alias names. The audio adapter consumes
// this owned queue (or callback); retaining requests keeps unavailable audio observable without misrouting IDs.
internal readonly record struct LuiCodLocalSoundRequest(int LocalClient, int ClientEntity, uint AliasId, bool Stop,
    float Volume = 1, int Timeshift = 0, bool Notify = false);

internal sealed partial class LuiCodEngine
{
    // cgDC[0] registry, separate from the database's complete Menu asset table.
    // CG_Init sets contextIndex=localClientNum; this PC port has one local client.
    readonly Dictionary<uint, uint> legacyHudMenus = new();
    // dc->Menus: the registration order, which is the paint order (Menu_PaintAll).
    readonly List<uint> legacyHudMenuOrder = [];
    internal int LegacyHudMenuCount => legacyHudMenus.Count;
    internal IReadOnlyList<uint> LegacyHudMenus => legacyHudMenuOrder;
    internal uint FindLegacyHudMenu(string name) => legacyHudMenus.GetValueOrDefault(LegacyMenuHash(name));
    internal void ClearLegacyHudMenus()
    {
        UnmountLegacyUiDisplayContexts();       // the animations end before the menus leave the registry
        legacyHudMenus.Clear();
        legacyHudMenuOrder.Clear();
    }

    static uint LegacyMenuHash(string name)
    {
        uint hash = 0x1505;
        foreach (byte c in Encoding.Latin1.GetBytes(name))
            hash = unchecked(hash * 33 + (uint)(c is >= (byte)'A' and <= (byte)'Z' ? c + 32 : c));
        return hash;
    }

    // CG_LoadHudMenu (client 007aa5xx): register the selected lists, never
    // every globally resident Menu asset. Missing lists/menus preserve NULL lookup.
    internal void LoadLegacyHudMenus()
    {
        ClearLegacyHudMenus();
        if (Assets is null) return;
        var db = Assets.Database;
        var z = db.Memory;
        void Add(string listName)
        {
            foreach (var list in db.AssetsOfType(XAssetType.MenuList).Where(a => a.Name == listName))
            {
                int count = z.I32(list.Header + L.MenuList.menuCount);
                uint menus = z.U32(list.Header + L.MenuList.menus);
                for (int i = 0; i < count; ++i)
                {
                    uint menu = z.U32(menus + (uint)i * 4);
                    uint name = z.U32(menu + L.menuDef_t.window + L.windowDef_t.name);
                    if (legacyHudMenus.TryAdd(LegacyMenuHash(z.CString(name)), menu))
                        legacyHudMenuOrder.Add(menu);
                }
            }
        }
        // Client007aa550 tests CL_IsSplitscreen004597c0. Its PC active
        // client count is0/1, so the split-screen list branch is unreachable.
        // The hardcore predicate0048c430 reads cg+68958 bit9.
        // CG_LoadHudMenu (server 00456610, t6zm 007a8830) tests sSessionModeState bit 0x10 first: a Zombies session
        // registers ui_mp/hud_zombies.txt (the cursor hint, owner draw 72, among its menus) and then the game type's list,
        // with neither the hardcore / spectator lists, ui_mp/hud.txt nor the hardcore test (t6zm 007a889a..007a88e6).
        void AddGameType()
        {
            ReadOnlySpan<byte> gameType = T6.Content.LuiCod.Dvars.Dvar_GetString(
                T6.Content.LuiCod.Dvars.Current.Dvar_FindVar("g_gametype"u8));
            Add("ui_mp/hud_" + Encoding.Latin1.GetString(gameType).TrimEnd('\0') + ".txt");
        }
        if ((sessionModeState & 0x10) != 0)
        {
            Add("ui_mp/hud_zombies.txt");
            AddGameType();
        }
        else
        {
            bool hardcore = (cgArray!.serverVisibilityBits & 0x200) != 0;
            Add("ui_mp/hud_hardcore.txt");
            Add("ui_mp/hud_spectator.txt");
            if (!hardcore)
            {
                Add("ui_mp/hud.txt");
                AddGameType();
            }
        }
        Add("ui_mp/hud_popups.txt");
        Add("ui_mp/hud_demo.txt");
        // The tail (t6mp 007aa6bc..007aa701, t6zm 007a891d..007a8962, the same instructions): CL_LocalClient_GetActiveCount
        // (t6mp 004c9850, t6zm 005dd310) == 1 picks "Compass", otherwise "Compass_mp"; Menus_FindByName (t6mp 008a15a0)
        // looks it up in cgDC. Found: cgsArray->compassWidth / compassHeight / compassY (+0x138c / +0x1390 / +0x1394) =
        // window.rect.w / h / y. Not found: the fields are left as they were.
        uint compass = FindLegacyHudMenu((clientUIActiveFlags & 1) != 0 ? "Compass" : "Compass_mp");
        if (compass != 0)
        {
            var cgs = cgsArray ?? throw new HksTrapException(0x007aa6e0, "CG_LoadHudMenu: cgsArray is NULL");
            uint rect = compass + L.menuDef_t.window + L.windowDef_t.rect;
            cgs.compassWidth = z.F32(rect + L.rectDef_s.w);
            cgs.compassHeight = z.F32(rect + L.rectDef_s.h);
            cgs.compassY = z.F32(rect + L.rectDef_s.y);
        }
    }

    // Menus_ShowByName 00601110 -> hash lookup008a15a0 -> flag OR00475c90.
    // No menu found is an ordinary return, not an invented LUI notification.
    internal void ShowLegacyHudMenu(int localClientNum, string name)
    {
        if (localClientNum != 0) throw new ArgumentOutOfRangeException(nameof(localClientNum));
        if (!legacyHudMenus.TryGetValue(LegacyMenuHash(name), out uint menu)) return;
        var z = Assets!.Database.Memory;
        uint flags = menu + L.menuDef_t.window + L.windowDef_t.dynamicFlags;
        z.W32(flags, z.U32(flags) | 4u);
    }

    // Exact client005548c0 switch: each strict timestamp gate independently
    // updates its field, then shows named menus from the registered cgDC list.
    internal void MenuShowNotify(int localClientNum, int type)
    {
        var cg = cgArray ?? throw new HksTrapException(0x005548c5, "CG_MenuShowNotify requires cgArray");
        bool single = (clientUIActiveFlags & 1) != 0; // CL_LocalClient_GetActiveCount004c9850
        void Show(ref int fadeTime, string menu)
        {
            if (fadeTime >= cg.time) return;
            fadeTime = cg.time;
            ShowLegacyHudMenu(localClientNum, menu);
        }
        switch (type)
        {
            case 0: Show(ref cg.healthFadeTime, single ? "Health" : "Health_mp"); break;
            case 1:
            case 5:
                if (cg.ammoFadeTime < cg.time)
                {
                    cg.ammoFadeTime = cg.time;
                    ShowLegacyHudMenu(localClientNum, single ? "weaponinfo" : "weaponinfo_mp");
                    if (single) ShowLegacyHudMenu(localClientNum, "weaponinfo_lowdef");
                }
                Show(ref cg.offhandFadeTime, single ? "offhandinfo" : "offhandinfo_mp");
                break;
            case 3: Show(ref cg.compassFadeTime, single ? "Compass" : "Compass_mp"); break;
            case 4: Show(ref cg.stanceFadeTime, single ? "stance" : "stance_mp"); break;
            case 6: Show(ref cg.scoreFadeTime, "objectiveinfo"); break;
            case 7: Show(ref cg.sprintFadeTime, single ? "sprintMeter" : "sprintMeter_mp"); break;
            case 8: Show(ref cg.vehicleControlsFadeTime, "RCBombHints"); break;
        }
    }

    public readonly Queue<LuiCodLocalSoundRequest> PendingLocalSounds = new();
    public Action<LuiCodLocalSoundRequest>? ClientLocalSound;
    internal void EmitLocalSound(LuiCodLocalSoundRequest request)
    {
        if (PendingLocalSounds.Count == 128) PendingLocalSounds.Dequeue();
        PendingLocalSounds.Enqueue(request);
        ClientLocalSound?.Invoke(request);
    }
}
