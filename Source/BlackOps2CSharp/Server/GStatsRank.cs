using System.Text;
using T6.Content.Gsc;
using static T6.Content.Gsc.VarType;

namespace T6.Game;

// ============================================================================
// G4 stats lane: the rank / XP builtins -- registerxp, addrankxp, addrankxpvalue, setrank, uploadstats -- from t6mp.
//
// The XP score-type table (t6mp 02425fb0, 12 bytes per entry, at most 512, count at 024277b0): entries sorted by the
// djb2 hash of the lowercased type name (h = 0x1505; h = h * 33 + tolower(c); 005baac0, inlined in registerxp), each
// {hash, float value, flags}; flags: bit 0 = registerxp's 3rd parameter == 1, bit 1 = 4th parameter == 1 (the score
// medal callback arm of addrankxp), bit 2 / bit 3 = the type has a name / a medal string in mp/scoreinfo.csv (core asset 10)
// column 7 / 8, bits 4..10 = the 5th parameter (& 0x7f), bits 11..19 = the 6th (score-info row, & 0x1ff). The table is the
// server game's (a C# array: no script- or wire-visible memory).
// ============================================================================

internal sealed partial class T6ServerGame
{
    const int XP_TABLE_MAX = 512;                       // (024277b0 - 02425fb0) / 12
    readonly int[] xpHash_ = new int[XP_TABLE_MAX];
    readonly float[] xpValue_ = new float[XP_TABLE_MAX];
    readonly uint[] xpFlags_ = new uint[XP_TABLE_MAX];
    int xpCount_;                                       // 024277b0

    /// <summary>The name hash registerxp / 005baac0 compute: NULL is 0; else h = 0x1505, h = h * 33 + tolower(c)
    /// (the CRT tolower 00a73d5d: ASCII in the C locale), bytes taken as signed chars (movsx).</summary>
    static int XpNameHash(string? name)
    {
        if (name == null)
            return 0;
        int h = 0x1505;
        foreach (byte b in Encoding.Latin1.GetBytes(name))
        {
            int c = (sbyte)b;
            if (c >= 'A' && c <= 'Z')
                c += 32;
            h = h * 33 + c;
        }
        return h;
    }

    /// <summary>G_InitGame (every level start and every restart): the gametype's rank script registers its whole XP type list again (registerxp), so the table
    /// starts empty. Without this a third G_InitGame on one game object (fast_restart then map_restart, or a map change) appends duplicates past 512 entries and
    /// registerxp traps. NOT RETAIL evidence: the retail table (02425fb0, count 024277b0) has no reset in the recovered sources; a retail process that restarts that
    /// often would overrun it, so the reset is the port's reading of the intended lifetime (the game's own, as the C# array already is).</summary>
    void ResetXpTable()
    {
        Array.Clear(xpHash_);
        Array.Clear(xpValue_);
        Array.Clear(xpFlags_);
        xpCount_ = 0;
    }

    void RegisterRankBuiltins()
    {
        Fn(0x0083f320, g => g.GScr_RegisterXP());
        Method(0x00847250, (g, entref) => g.GScr_AddRankXP(entref));
        Method(0x008462d0, (g, entref) => g.GScr_AddRankXPValue(entref));
        Method(0x00829850, (g, entref) => g.GScr_SetRank(entref));
        Fn(0x00840580, g => g.GScr_UploadStats());
    }

    // ===== t6mp 0083f320: GScr_RegisterXP(name, value [, flag2 [, flag3 [, p4 [, row]]]]) =====
    // (The retail "must take between 2 and 6 parameters" test is `count < 2 && count > 6`: never true.) hash = the
    // name's; value = Scr_GetFloat(1); the flags are parameters 2 and 3 == 1; p4 = Scr_GetInt(4); row = Scr_GetInt(5)
    // when <= 0x1ff, else -1. The first slot whose hash is greater than the new one (or an empty / end slot) takes
    // the entry (0083f260): later slots are shifted up; a full table (512) silently ignores the call.
    void GScr_RegisterXP()
    {
        uint count = inst.gScrVmPub.outparamcount;
        int hash = XpNameHash(S(GscVm.Scr_GetString(inst, 0)));
        float value = (float)GscVm.Scr_GetFloat(inst, 1);
        int row = -1;
        uint flag2 = 0, flag3 = 0;
        int p4 = 0;
        if (count > 2)
            flag2 = GscVm.Scr_GetInt(inst, 2) == 1 ? 1u : 0u;
        if (count > 3)
            flag3 = GscVm.Scr_GetInt(inst, 3) == 1 ? 1u : 0u;
        if (count > 4)
            p4 = GscVm.Scr_GetInt(inst, 4);
        if (count > 5)
        {
            int r = GscVm.Scr_GetInt(inst, 5);
            if ((uint)r <= 0x1ff)
                row = r;
        }
        for (int i = 0; i < XP_TABLE_MAX; ++i)
        {
            if (i >= xpCount_ || xpHash_[i] == 0)
            {
                XpSetEntry(i, hash, value, flag2, flag3, p4, row);
                return;
            }
            if (hash < xpHash_[i])
            {
                if (xpCount_ >= XP_TABLE_MAX)
                    throw Trap(0x0083f453, "registerxp: shifting a full XP table (retail overruns the table into the counter)");
                int move = xpCount_ - i;
                Array.Copy(xpHash_, i, xpHash_, i + 1, move);
                Array.Copy(xpValue_, i, xpValue_, i + 1, move);
                Array.Copy(xpFlags_, i, xpFlags_, i + 1, move);
                xpHash_[i] = 0;
                xpValue_[i] = 0;
                xpFlags_[i] = 0;
                XpSetEntry(i, hash, value, flag2, flag3, p4, row);
                return;
            }
        }
    }

    // ===== t6mp 0083f260: the XP entry writer (hash, value, flags; the two scoreinfo lookups) =====
    void XpSetEntry(int slot, int hash, float value, uint flag2, uint flag3, int p4, int row)
    {
        xpHash_[slot] = hash;
        xpValue_[slot] = value;
        uint flags = (((uint)(row & 0x1ff) << 7 | (uint)(p4 & 0x7f)) << 3 | (flag3 & 1)) << 1;
        flags |= (xpFlags_[slot] & 0xfff0000c) | (flag2 & 1);
        xpFlags_[slot] = flags;
        T6.Content.Ui.T6StringTable table = env_.BG_GetCoreAsset(10);
        int index = (int)(flags >> 11 & 0x1ff);
        if (table.GetColumnValueForRow(index, 7).Length != 0)
            xpFlags_[slot] |= 4;
        if (table.GetColumnValueForRow(index, 8).Length != 0)
            xpFlags_[slot] |= 8;
        ++xpCount_;
    }

    // ===== t6mp 0083f4b0: the XP table lookup by hash: the FIRST entry with that hash, or -1 =====
    // (A binary search over [0, count] with signed compares; a match with an equal predecessor narrows to the left.)
    int XpFind(int hash)
    {
        int lo = 0, hi = xpCount_;
        while (hi >= 0 && lo <= hi)
        {
            int mid = (hi + lo) / 2;
            int h = mid < XP_TABLE_MAX ? xpHash_[mid] : 0;
            if (hash > h)
                lo = mid + 1;
            else if (hash < h)
                hi = mid - 1;
            else if (mid > 0 && xpHash_[mid - 1] == h)
                hi = mid - 1;
            else
                return mid;
        }
        return -1;
    }

    // ===== t6mp 00847250: GScr_AddRankXP(type [, weapon [, popup [, multiplier]]]) (method) =====
    void GScr_AddRankXP(scr_entref_t entref)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
        {
            GscVm.Scr_Error(inst, "AddRankXP: entity must be a player entity", false);
            return;
        }
        uint count = inst.gScrVmPub.outparamcount;
        int multiplier = 0;
        if (count > 3 && GscVm.Scr_GetType(inst, 3) != 0)
            multiplier = GscVm.Scr_GetInt(inst, 3);
        int weaponItem = -1;
        if (count > 1 && GscVm.Scr_GetType(inst, 1) != 0)
        {
            // 0083f1f0: a string is a weapon name (62c7f0); any other type is "addweaponstat: Expected strings or
            // integers only."
            if (GscVm.Scr_GetType(inst, 1) != VAR_STRING)
            {
                GscVm.Scr_Error(inst, "addweaponstat: Expected strings or integers only.", false);
                return;
            }
            string weaponName = S(GscVm.Scr_GetString(inst, 1));
            weaponItem = BaseWeaponItemIndex(weaponName);
            if (weaponItem == -1)
            {
                GscVm.Scr_Error(inst, $"addweaponstat: invalid weapon {weaponName} passed.", false);
                return;
            }
        }
        bool popup = false;
        if (inst.gScrVmPub.outparamcount > 2 && GscVm.Scr_GetType(inst, 2) != 0)
            popup = GscVm.Scr_GetInt(inst, 2) == 1;
        string name = S(GscVm.Scr_GetString(inst, 0));
        int slot = XpFind(XpNameHash(name));
        if (slot < 0)
        {
            GscVm.Scr_Error(inst, $"AddRankXP: score type {name} not found", false);
            return;
        }
        int xp = (int)xpValue_[slot];
        if (xp == 0)
            return;
        if (count > 3 && multiplier > 0)
            xp = (int)((float)multiplier * 0.01f * (float)xp);
        uint flags = xpFlags_[slot];
        if (xp > 0)
        {
            if ((flags & 2) != 0)
            {
                GscVm.Scr_AddInt(inst, (int)(flags >> 11 & 0x1ff));
                Scripts.ExecEntThreadAndFree(this, mem.I32(ent + GE.s_number), g_scr_data.medal_callback, 1);
            }
            if (Com_SessionMode_IsOnlineGame() && DvarBool("sv_running"))
                OnlineGap(0x0084744e, "AddRankXP: MatchRecorder_RecordScoreEvent (match telemetry)");
            if ((flags & 2) != 0)
                AddRankDemoBookmark(8, mem.I32(ent + GE.s_number), (int)(flags >> 4 & 0x7f));
            else if (popup)
                AddRankDemoBookmark(7, mem.I32(ent + GE.s_number), (int)(flags >> 4 & 0x7f));
        }
        if (StatDvar("scr_disableSetDStat") || !Com_SessionMode_IsOnlinePublicGame() || Com_GameMode_IsMode(6))
            return;
        if (xp > 0)
            AddRankXPOnline(ent, xp, flags, name, weaponItem, count);
    }

    // ===== recomp 005bfff0 GScr_AddRankXP, the stats arm (GScr_ShouldSetDStats, not a league game) =====
    // The xp (scaled when the score type is double XP: flag bit 2) goes onto the player's rank XP (GScr_AddRankXPToPlayerEnt); a score type that
    // counts as a player stat or a medal adds 1 to the PlayerStatsList stat of its name (a medal: its scoreinfo.csv column 2). The weapon (gun) XP of a
    // score type with the gun XP column (flag bit 3) and a held weapon goes through AddGunXp (GStatsChallenges.cs). The match recorder lines are
    // telemetry.
    void AddRankXPOnline(uint ent, int xp, uint flags, string name, int weaponItem, uint paramCount)
    {
        int slot = mem.I32(ent + GE.s_number);
        int baseXp = xp;
        if ((flags & 4) != 0)
            xp = GScr_GetXPScaled(xp);
        GScr_AddRankXPToPlayerEnt(ent, slot, xp);
        if ((flags & 3) != 0)
        {
            string stat = (flags & 2) != 0 ? env_.BG_GetCoreAsset(10).GetColumnValueForRowText((int)(flags >> 11 & 0x1ff), 2) : name;
            GScr_AddPlayerStatInternal(ent, slot, stat, 1);
        }
        if ((flags & 8) != 0)
            AddGunXp(ent, slot, baseXp, weaponItem, paramCount);
    }

    // ===== t6mp 008462d0: GScr_AddRankXPValue(?, amount-string) (method) =====
    // The amount is atoi(Scr_GetString(1)); non-zero: the scaled XP (006d7ed0) goes to 006bde00, which does nothing
    // unless scr_disableSetDStat is clear and the match is an online public game.
    void GScr_AddRankXPValue(scr_entref_t entref)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
        {
            GscVm.Scr_Error(inst, "AddRankXPValue: entity must be a player entity", false);
            return;
        }
        int amount = StatAtoi(GscVm.Scr_GetString(inst, 1));
        if (amount == 0)
            return;
        // 005c0700: GScr_GetXPScaled then GScr_AddRankXPToPlayerEnt, which does nothing without stats to set (GStatsDdl.cs).
        GScr_AddRankXPToPlayerEnt(ent, mem.I32(ent + GE.s_number), GScr_GetXPScaled(amount));
    }

    // ===== t6mp 00829850: GScr_SetRank(rank [, prestige]) (method) =====
    // client + 0x5558 = rank (<= 0xff, else "'%i' is an illegal rank value.  Must be less than %i.\n"); a second
    // parameter sets client + 0x555c (same bound, "... illegal prestige value ...").
    void GScr_SetRank(scr_entref_t entref)
    {
        uint client = StatClientOf(entref);
        int rank = GscVm.Scr_GetInt(inst, 0);
        if ((uint)rank > 0xff)
        {
            GscVm.Scr_Error(inst, $"'{rank}' is an illegal rank value.  Must be less than {0x100}.\n", false);
            return;
        }
        mem.I32(client + GCH.Rank) = rank;
        if (inst.gScrVmPub.outparamcount < 2)
            return;
        int prestige = GscVm.Scr_GetInt(inst, 1);
        if ((uint)prestige > 0xff)
        {
            GscVm.Scr_Error(inst, $"'{prestige}' is an illegal prestige value.  Must be less than {0x100}.\n", false);
            return;
        }
        mem.I32(client + GCH.Prestige) = prestige;
    }

    // The player methods that name the entity in their error: "not an entity" for a class other than 0, "entity %i is
    // not a player" (both Scr_ObjectError, t6mp 006303e0) for a non-client.
    uint StatClientOf(scr_entref_t entref)
    {
        if (entref.classnum != 0)
            GscVm.Scr_ObjectError(inst, "not an entity");
        uint ent = T6GameMemory.Ent(entref.entnum);
        uint client = mem.U32(ent + GE.client);
        if (client == 0)
            GscVm.Scr_ObjectError(inst, $"entity {entref.entnum} is not a player");
        return client;
    }

    // ===== t6mp 00840580 (t6zm 0083e910): GScr_UploadStats([player]) =====
    // No parameter: the all-clients upload (00429520); else the player entity (Scr_GetEntity(0)): a non-client is
    // "Non-player entity passed to UploadStats()"; a client number below com_maxclients (00441060 of the dvar at
    // 025e456c) uploads that client's stats (00685290). Both uploads are the reliable server command "%c" 'n' (0x6e,
    // SV_SendServerCommand(cl, 1, ...) 00624fe0) to each svs client in state >= 3: the client runs the stats upload.
    void GScr_UploadStats()
    {
        if (inst.gScrVmPub.outparamcount == 0)
        {
            int count = DvarInt("com_maxclients");
            for (int n = 0; n < count; ++n)
                SV_UploadStatsCommand(svs_clients[n]);
            return;
        }
        scr_entref_t entref = GscVm.Scr_GetEntityRef(inst, 0);
        if (entref.classnum != 0)
        {
            GscVm.Scr_ParamError(inst, 0, "not an entity");
            return;
        }
        uint ent = T6GameMemory.Ent(entref.entnum);
        if (mem.U32(ent + GE.client) == 0)
        {
            GscVm.Scr_Error(inst, "Non-player entity passed to UploadStats()", false);
            return;
        }
        int number = mem.I32(ent + GE.s_number);
        if (number < DvarInt("com_maxclients"))
            SV_UploadStatsCommand(svs_clients[number]);
    }

    // t6mp 00685290 / the 00429520 loop body: svs.clients[n] (0x4e180 bytes each, 0291c0c0) in state >= 3 gets the
    // reliable "%c" (0x6e) command.
    void SV_UploadStatsCommand(client_t client)
    {
        if (client.state >= 3)
            SV_SendServerCommand(client, 1, "n");
    }

    // The CRT atoi (00a7300a) over a script string: optional leading whitespace and sign, then decimal digits.
    static int StatAtoi(ReadOnlySpan<byte> s)
    {
        int i = 0;
        while (i < s.Length && (s[i] == ' ' || (s[i] >= 9 && s[i] <= 13)))
            ++i;
        bool negative = false;
        if (i < s.Length && (s[i] == '-' || s[i] == '+'))
            negative = s[i++] == '-';
        int value = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
            value = unchecked(value * 10 + (s[i++] - '0'));
        return negative ? unchecked(-value) : value;
    }
}
