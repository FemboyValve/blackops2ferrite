using System.Globalization;
using System.Text;
using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The cgame's configstring handling: CG_ConfigStringModified (t6mp 007d0670, run by the '2' server command after
// CL_ConfigstringModified stored the string) and CG_SetConfigValues (t6mp 006f4d80, CG_Init's pass over the gamestate).
// Index map (t6mp CS_* values, the dispatch's ranges): 0 serverinfo, 3 server id, 7 cull distance, 0xa fog, 0xc game end
// time, 0xd map center, 0xe time scale, 0xf / 0x10 / 0x11 / 0x12 vote, 0x16 red crosshairs, 0x17.. / 0x143.. player and
// weapon info, 0x168..0x187 objective info, 0x1e8.. localized strings (hud elem text), 0x3e8.. client systems, 0x422
// north yaw, 0x423 minimap, 0x424 / 0x425 vision sets, 0x436.. models, 0x636.. effects, 0x82a.. materials, 0xa2a.. icons, 0xa81 registered weapons.
// A case that writes a field the LUI HUD reads is ported; a case that feeds the renderer / sound / asset registration
// (nothing the HUD reads) is reported once as not ported with its t6mp address.
// ============================================================================
internal sealed partial class LuiCodCgameHudState
{
    readonly HashSet<uint> reportedConfigCases_ = [];

    /// <summary>CG_ConfigStringModified's case 0xe, CG_ParseTimeScale (CS_SLOWMOTION text, cg.time): the host's slow-motion
    /// owner (g_slowmoCommon is client process state). Without one the case is reported as not ported.</summary>
    internal Action<string, int>? ParseTimeScale;

    void NotRead(uint handler, string what)
    {
        if (reportedConfigCases_.Add(handler))
            LuiCodSeam.Print($"T6 cgame: configstring case {what} (t6mp {handler:x8}) is not ported: nothing the LUI HUD reads\n");
    }

    // ===== t6mp 007d0670: CG_ConfigStringModified(localClientNum) =====
    void CG_ConfigStringModified(int localClientNum)
    {
        LuiCodCgs cgs = engine_.cgsArray ?? throw new HksTrapException(0x0113f168, "CG_ConfigStringModified: cgsArray is NULL");
        LuiCodCgame cg = engine_.cgArray ?? throw new HksTrapException(0x0113f18c, "CG_ConfigStringModified: cgArray is NULL");
        int index = LuiCodSeam.atoi(LuiCStr.Copy(args_.Cmd_Argv(1)));
        ConfigStringCase(localClientNum, cg, cgs, index);
    }

    void ConfigStringCase(int localClientNum, LuiCodCgame cg, LuiCodCgs cgs, int index)
    {
        LuiCodGameState state = engine_.gameState;
        ReadOnlySpan<byte> value = state.Get(index);
        if (index is >= 0x92a and <= 0xa29)
            return;                                         // 007d06bd: nothing
        if (index == 0xa81)
        {
            NotRead(0x006f5580, "0xa81 (the registered weapons bitmap: CG_RegisterWeapon, weapon agent G5a)");
            return;
        }
        if (index == 0)
        {
            ParseServerGametype(cgs, value);
            return;
        }
        if (index is >= 0x17 and < 0x143)
        {
            NotRead(0x00458830, "0x17..0x142 (name / value pair registration, 4db160)");
            return;
        }
        if (index is >= 0x143 and < 0x155)
        {
            NotRead(0x006bb260, "0x143..0x154 (CG_ParsePlayerInfos: the party / voice registry)");
            return;
        }
        if (index == 7)
        {
            NotRead(0x00502780, "7 (CG_ParseCullDist: the renderer's cull distance)");
            return;
        }
        if (index == 0xe)
        {
            // CG_ParseTimeScale (t6mp 0041deb0 / t6zm 004b9750): the client process's slow-motion owner (the host's).
            if (ParseTimeScale is { } parse) parse(System.Text.Encoding.Latin1.GetString(value), cg.time);
            else NotRead(0x0041deb0, "0xe (CG_ParseTimeScale: the game time scale)");
            return;
        }
        if (index == 0xf)
        {
            cgs.voteTime = LuiCodSeam.atoi(LuiCStr.Copy(value));             // 007d0758: cgs + 0x1bc
            return;
        }
        if (index == 0x11)
        {
            cgs.voteYes = LuiCodSeam.atoi(LuiCStr.Copy(value));              // cgs + 0x1c0
            return;
        }
        if (index == 0x12)
        {
            cgs.voteNo = LuiCodSeam.atoi(LuiCStr.Copy(value));               // cgs + 0x1c4
            return;
        }
        if (index == 0x10)
        {
            cgs.voteString = ParseVoteString(value);                         // 007cfbc0
            return;
        }
        if (index == 0xd)
        {
            ParseMapCenter(state.Get(0xd));                                  // 0062d860
            return;
        }
        if (index == 0xc)
        {
            CG_ParseGameEndTime(localClientNum, cgs);                        // 006966f0
            return;
        }
        if (index == 0xa)
        {
            CG_ParseFog(localClientNum);
            return;
        }
        if (index is >= 0x436 and < 0x636)
        {
            NotRead(0x007257b0, "0x436..0x635 (model precache handles)");
            return;
        }
        if (index is >= 0x636 and < 0x6fa)
        {
            NotRead(0x00513250, "0x636..0x6f9 (effect precache handles)");
            return;
        }
        if (index is >= 0x7fa and <= 0x809)
        {
            RegisterShellShock(index-BgShellShock.ConfigstringBase,value,false);
            return;
        }
        if (index is >= 0xa2a and < 0xa41)
        {
            NotRead(0x00734000, "0xa2a..0xa40 (status / head icon materials)");
            return;
        }
        if (index is >= 0x82a and <= 0x929)
        {
            NotRead(0x007cfba0, "0x82a..0x929 (precached materials)");
            return;
        }
        switch (index)
        {
            case 0x422:
                LuiCod.CG_NorthDirectionChanged_desc();                     // 007d08b9: 006832e0 (CS_NORTHYAW)
                return;
            case 0x423:
                LuiCod.CG_ParseMinimap_desc();                              // 007d08ce: 004959f0
                return;
            // 0x424 / 0x425 / 0xaf2: CG_VisionSetConfigString_Naked (00555f10) / _Night (00527b20) / _LastStand
            // (0045b580), the cgame vision set owner's (VisionSetConfigString).
            case 0x424:
                if (VisionSetConfigString is { } naked) naked(index, value.ToArray());
                else NotRead(0x00555f10, "0x424 (the naked vision set)");
                return;
            case 0x425:
                if (VisionSetConfigString is { } night) night(index, value.ToArray());
                else NotRead(0x00527b20, "0x425 (the night vision set)");
                return;
            case 0xaf2:
                if (VisionSetConfigString is { } lastStand) lastStand(index, value.ToArray());
                else NotRead(0x0045b580, "0xaf2 (the last stand vision set)");
                return;
            case 0x16:
                cgs.redCrosshairs = LuiCodSeam.atoi(LuiCStr.Copy(value));   // 007d0927: cgs + 0x2c8
                return;
        }
        if (index is >= 0x168 and <= 0x187)
            CG_ParseObjectiveInfo(cg, index);                                // 005b10c0
    }

    // ===== t6mp 007cfbc0: the vote string (CS 0x10) =====
    // The configstring with each escaped token expanded (4162b0), kept to 0x100 bytes, translated by 0047a240 "vote
    // string" into cgs + 0x1c8. A plain string passes through; a string with a localized reference is the message
    // path (SEH_LocalizeTextMessage), not ported.
    static byte[] ParseVoteString(ReadOnlySpan<byte> value)
    {
        if (value.IndexOf((byte)0x15) >= 0)
            throw new HksTrapException(0x004162b0, "the vote string with a localized reference (SEH_LocalizeTextMessage) is not ported");
        return value.Length > 0xff ? value[..0xff].ToArray() : value.ToArray();
    }

    static bool TryParseFloats(ReadOnlySpan<byte> value, Span<float> into)
    {
        string[] parts = Encoding.Latin1.GetString(value).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < into.Length && i < parts.Length; ++i)
        {
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
                return false;
            into[i] = v;
        }
        return true;
    }

    // ===== t6mp 0062d860: the map center (CS 0xd): sscanf("%f %f %f") into cls.mapCenter (011c7f04..0c) =====
    void ParseMapCenter(ReadOnlySpan<byte> value) => TryParseFloats(value, engine_.mapCenter);

    // ===== t6mp 006966f0: CG_ParseGameEndTime(localClientNum) =====
    // cgs->gameEndTime (+0x1b8) = atoi(configstring 0xc); then the game timer publication 00408ca0 for the local
    // client's controller (00534d70).
    void CG_ParseGameEndTime(int localClientNum, LuiCodCgs cgs)
    {
        cgs.gameEndTime = LuiCodSeam.atoi(LuiCStr.Copy(engine_.gameState.Get(0xc)));
        LuiCod.LUIX_HUD_UpdateGameTimer(LuiCodSeam.Com_LocalClient_GetControllerIndex(localClientNum));
    }

    // ===== t6mp 005b10c0: the objective info (CS 0x168 + i) =====
    // cg + 0x820e8 + i * 0x1c: "" -> ent 0x3ff (nothing else touched); else "\ent\" (atoi, empty: 0x3ff), "\offs\"
    // ("%f %f %f", zeroed first; empty: stays zero), "\mat\" and "\offmat\" (atoi, empty: -1), "\flags\" (atoi, empty:
    // 0).
    void CG_ParseObjectiveInfo(LuiCodCgame cg, int index)
    {
        LuiCodObjectiveConfig o = cg.objectiveConfig[index - 0x168];
        ReadOnlySpan<byte> info = engine_.gameState.Get(index);
        if (info.Length == 0)
        {
            o.ent = 0x3ff;
            return;
        }
        o.ent = IntOr(LuiCodParty.Info_ValueForKey(info, "ent"u8), 0x3ff);
        o.offs[0] = o.offs[1] = o.offs[2] = 0.0f;
        ReadOnlySpan<byte> offs = LuiCodParty.Info_ValueForKey(info, "offs"u8);
        if (offs.Length != 0)
            TryParseFloats(offs, o.offs);
        o.mat = IntOr(LuiCodParty.Info_ValueForKey(info, "mat"u8), -1);
        o.offmat = IntOr(LuiCodParty.Info_ValueForKey(info, "offmat"u8), -1);
        o.flags = IntOr(LuiCodParty.Info_ValueForKey(info, "flags"u8), 0);
    }

    static int IntOr(ReadOnlySpan<byte> v, int empty) => v.Length == 0 ? empty : LuiCodSeam.atoi(LuiCStr.Copy(v));

    // CG_ParseServerInfo 004ca2c5..004ca2df: strncpy(cgs +0x30,
    // Info_ValueForKey(CS_SERVERINFO, "g_gametype"), 0x20). This fixed buffer
    // belongs to the received gamestate, rather than the listen-server dvar.
    static void ParseServerGametype(LuiCodCgs cgs, ReadOnlySpan<byte> info)
    {
        ReadOnlySpan<byte> value = LuiCodParty.Info_ValueForKey(info, "g_gametype"u8);
        cgs.gametype.AsSpan().Clear();
        value[..Math.Min(value.Length, cgs.gametype.Length)].CopyTo(cgs.gametype);
    }

    // ===== t6mp 00610db1: the gamestate case of CL_ParseServerMessage, after CL_ParseGamestate =====
    // cgs->redCrosshairs (+0x2c8) = atoi(CS 0x16), then the cgame's per-string parses in order: cull distance (7,
    // 00502780), server info (0, 004ca290), 00458830, the map center (0xd, 0062d860), the game end time (0xc, 006966f0:
    // with the game timer publication), fog (0xa, 0060f460), the compass north (0x422, 006832e0, which itself ends in
    // CG_ParseMinimap) and the minimap (0x423, 004959f0).
    void CL_ParseGamestatePass(int localClientNum)
    {
        LuiCodCgs cgs = engine_.cgsArray!;
        cgs.redCrosshairs = LuiCodSeam.atoi(LuiCStr.Copy(engine_.gameState.Get(0x16)));
        NotRead(0x00502780, "7 (CG_ParseCullDist: the renderer's cull distance)");
        ParseServerGametype(cgs, engine_.gameState.Get(0));
        NotRead(0x00458830, "0x17..0x142 (name / value pair registration, 4db160)");
        ParseMapCenter(engine_.gameState.Get(0xd));
        CG_ParseGameEndTime(localClientNum, cgs);
        CG_ParseFog(localClientNum);
        LuiCod.CG_NorthDirectionChanged_desc();                             // 00610e10: 006832e0
        LuiCod.CG_ParseMinimap_desc();                                      // 00610e16: 004959f0
    }

    // ===== t6mp 006f4d80: CG_SetConfigValues(localClientNum) =====
    // CG_Init's pass: the map center (0xd), the cull distance (7), the fog switch, the script menus (0x80a..), the icon
    // and material registrations, cgs.gameEndTime = atoi(0xc) then the game timer publication 00408ca0, the vision sets,
    // the leaderboards (0xaf3). Ported: the map center and the game end time; the rest feeds the renderer / assets.
    void CG_SetConfigValues(int localClientNum)
    {
        LuiCodCgs cgs = engine_.cgsArray!;
        ParseMapCenter(engine_.gameState.Get(0xd));
        engine_.cgArray!.Fog.Switch(0,engine_.cgArray.time,0);
        RegisterInitialShellShocks();
        NotRead(0x006f4d80, "CG_SetConfigValues' cull distance / script menus / material registrations / vision sets / leaderboards");
        CG_ParseGameEndTime(localClientNum, cgs);
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>cls.mapCenter (t6mp 011c7f04): the map center the server's CS 0xd sets.</summary>
    public readonly float[] mapCenter = new float[3];
}
