using T6.Content.Gsc;
using T6.Content.LuiCod;

namespace T6.Game;

// ============================================================================
// G4: hud elems (g_hudelem + the HudElem method / field tables), transcribed from t6mp. The dedicated server's
// reconstruction (CIL parts 72/73, g_hudelem.cpp) names the functions but is not authoritative: every body below is
// what the t6mp instructions do (they differ from the reference in places, noted at the function). Docs/T6HudPort.md.
//
// Storage: g_hudelems (GHud.cs). A hud elem is a game_hudelem_s (0x88): elem (hudelem_s, 0x7c) + clientNum (+0x7c) +
// team (+0x80) + archived (+0x84); slot free = elem.type == 0.
// Script side: the class-1 entity objects (Scr_GetEntityId classnum 1); the VM reads / writes a field through
// Hud_GetObjectField / Hud_SetObjectField (the field table index is the offset), and calls the methods through
// GscNatives under their t6mp handler addresses.
// ============================================================================

internal sealed partial class T6ServerGame
{
    // hudelem_s members (GL.hudelem_s; identical in t6mp: HudElem_Alloc 0061a970 stores them at these offsets).
    const int HE_x = GL.hudelem_s.x, HE_y = GL.hudelem_s.y, HE_z = GL.hudelem_s.z;
    const int HE_fontScale = GL.hudelem_s.fontScale, HE_fromFontScale = GL.hudelem_s.fromFontScale;
    const int HE_fontScaleStartTime = GL.hudelem_s.fontScaleStartTime;
    const int HE_color = GL.hudelem_s.color, HE_fromColor = GL.hudelem_s.fromColor;
    const int HE_fadeStartTime = GL.hudelem_s.fadeStartTime, HE_scaleStartTime = GL.hudelem_s.scaleStartTime;
    const int HE_fromX = GL.hudelem_s.fromX, HE_fromY = GL.hudelem_s.fromY, HE_moveStartTime = GL.hudelem_s.moveStartTime;
    const int HE_time = GL.hudelem_s.time, HE_duration = GL.hudelem_s.duration, HE_value = GL.hudelem_s.value;
    const int HE_sort = GL.hudelem_s.sort, HE_glowColor = GL.hudelem_s.glowColor, HE_fxBirthTime = GL.hudelem_s.fxBirthTime;
    const int HE_flags = GL.hudelem_s.flags, HE_targetEntNum = GL.hudelem_s.targetEntNum;
    const int HE_fontScaleTime = GL.hudelem_s.fontScaleTime, HE_fadeTime = GL.hudelem_s.fadeTime, HE_label = GL.hudelem_s.label;
    const int HE_width = GL.hudelem_s.width, HE_height = GL.hudelem_s.height;
    const int HE_fromWidth = GL.hudelem_s.fromWidth, HE_fromHeight = GL.hudelem_s.fromHeight;
    const int HE_scaleTime = GL.hudelem_s.scaleTime, HE_moveTime = GL.hudelem_s.moveTime, HE_text = GL.hudelem_s.text;
    const int HE_fxLetterTime = GL.hudelem_s.fxLetterTime, HE_fxDecayStartTime = GL.hudelem_s.fxDecayStartTime;
    const int HE_fxDecayDuration = GL.hudelem_s.fxDecayDuration;
    const int HE_fxRedactDecayStartTime = GL.hudelem_s.fxRedactDecayStartTime;
    const int HE_fxRedactDecayDuration = GL.hudelem_s.fxRedactDecayDuration;
    const int HE_type = GL.hudelem_s.type, HE_font = GL.hudelem_s.font, HE_alignOrg = GL.hudelem_s.alignOrg;
    const int HE_alignScreen = GL.hudelem_s.alignScreen, HE_materialIndex = GL.hudelem_s.materialIndex;
    const int HE_offscreenMaterialIdx = GL.hudelem_s.offscreenMaterialIdx, HE_fromAlignOrg = GL.hudelem_s.fromAlignOrg;
    const int HE_fromAlignScreen = GL.hudelem_s.fromAlignScreen, HE_soundID = GL.hudelem_s.soundID;
    const int HE_ui3dWindow = GL.hudelem_s.ui3dWindow;
    // game_hudelem_s members after elem.
    const int GHE_clientNum = GL.game_hudelem_s.clientNum, GHE_team = GL.game_hudelem_s.team, GHE_archived = GL.game_hudelem_s.archived;

    // he_type_t values the builtins store (the HE_TYPE_* of the reference; t6mp stores the immediates).
    const byte HE_TYPE_TEXT = 1, HE_TYPE_VALUE = 2, HE_TYPE_PLAYERNAME = 3, HE_TYPE_MAPNAME = 4, HE_TYPE_GAMETYPE = 5,
        HE_TYPE_SCORE = 7, HE_TYPE_MATERIAL = 8, HE_TYPE_TIMER_DOWN = 9, HE_TYPE_TIMER_UP = 10, HE_TYPE_TENTHS_TIMER_DOWN = 11,
        HE_TYPE_TENTHS_TIMER_UP = 12, HE_TYPE_CLOCK_DOWN = 13, HE_TYPE_CLOCK_UP = 14, HE_TYPE_WAYPOINT = 15, HE_TYPE_PERKS = 16;

    ref T Hm<T>(uint he, int offset) where T : unmanaged => ref mem.R<T>(he + (uint)offset);

    // ---- x87 / SSE conversions the hud code uses ----

    /// <summary>x87 fistp to a 32-bit integer in round-to-nearest-even (the default control word); a NaN or an
    /// out-of-range value stores the integer indefinite 0x80000000.</summary>
    static int X87Fistp(double value)
    {
        if (double.IsNaN(value))
            return int.MinValue;
        double r = Math.Round(value, MidpointRounding.ToEven);
        return r >= 2147483648.0 || r < -2147483648.0 ? int.MinValue : (int)r;
    }

    /// <summary>The 2^-30 biased constant at t6mp 00c085f8 (3e10000000000000) the colour / alpha / lerp-time stores add.</summary>
    const double Epsilon2m30 = 9.313225746154785e-10;

    /// <summary>The constant at t6mp 00c275d8 (3fdfffffff000000) the timer / clock stores add.</summary>
    const double HalfMinusEpsilon = 0.4999999990686774;

    /// <summary>The colour / glow colour component store (t6mp 0082d8a0 / 0082dac0): clamp to [0, 1] with two comiss tests
    /// that a NaN passes through ((x - 1) >= 0 -> 1.0; -x >= 0 -> 0.0), * 255 in float, then x87 fld float + fadd 2^-30 +
    /// fistp, the low byte.</summary>
    static byte HudColorByte(float x)
    {
        if (x - 1.0f >= 0.0f)
            x = 1.0f;
        if (-x >= 0.0f)
            x = 0.0f;
        return (byte)X87Fistp((double)(x * 255.0f) + Epsilon2m30);
    }

    /// <summary>The alpha / glow alpha store (t6mp 0082da10 / 0082dc30): the parameter is the x87 value (a float's or an
    /// int's exact double); only the first test runs in x87 on the unrounded value, the rest as HudColorByte.</summary>
    static byte HudAlphaByte(double v)
    {
        float x = v - 1.0 >= 0.0 ? 1.0f : (float)v;
        return HudColorByte(x);
    }

    // ---- script-string / entity helpers ----

    /// <summary>Scr_AddObject of the class-1 entity object of g_hudelems[index] (t6mp 006c8db0: Scr_GetEntityId(0, index, 1,
    /// primaryLocalClient) + Scr_AddObject, 00043c160).</summary>
    void Scr_AddHudElem(uint he)
    {
        int index = (int)((he - HudElemsAddress) / HUDELEM_SIZE);
        GscVm.Scr_AddObject(inst, GscVariable.Scr_GetEntityId(inst, index, 1, 0));
    }

    // ===== t6mp 0061a970: HudElem_Alloc(clientNum, team) (server 00595830) =====
    // The first slot with elem.type == 0; only the members below are reset (the redact decay times and
    // offscreenMaterialIdx keep their old values, as retail); elem.type = 1 (text), font scale 1.0, archived = 1.
    // 0 when all 1116 slots are in use.
    public uint HudElem_Alloc(int clientNum, int team)
    {
        for (int i = 0; i < MAX_HUDELEMS; ++i)
        {
            uint he = HudElem(i);
            if (Hm<byte>(he, HE_type) != 0)
                continue;
            Hm<uint>(he, HE_glowColor) = 0;
            Hm<uint>(he, HE_fromColor) = 0;
            Hm<int>(he, HE_fadeStartTime) = 0;
            Hm<uint>(he, HE_flags) = 0;
            Hm<int>(he, HE_fxBirthTime) = 0;
            Hm<int>(he, HE_moveStartTime) = 0;
            Hm<int>(he, HE_fontScaleStartTime) = 0;
            Hm<byte>(he, HE_materialIndex) = 0;
            Hm<int>(he, HE_scaleStartTime) = 0;
            Hm<int>(he, HE_time) = 0;
            Hm<int>(he, HE_duration) = 0;
            Hm<short>(he, HE_targetEntNum) = 0x3ff;
            Hm<short>(he, HE_text) = 0;
            Hm<short>(he, HE_fontScaleTime) = 0;
            Hm<short>(he, HE_fadeTime) = 0;
            Hm<short>(he, HE_label) = 0;
            Hm<short>(he, HE_width) = 0;
            Hm<short>(he, HE_height) = 0;
            Hm<short>(he, HE_fromWidth) = 0;
            Hm<short>(he, HE_fromHeight) = 0;
            Hm<short>(he, HE_scaleTime) = 0;
            Hm<short>(he, HE_moveTime) = 0;
            Hm<short>(he, HE_fxLetterTime) = 0;
            Hm<short>(he, HE_fxDecayStartTime) = 0;
            Hm<short>(he, HE_fxDecayDuration) = 0;
            Hm<float>(he, HE_x) = 0.0f;
            Hm<float>(he, HE_y) = 0.0f;
            Hm<float>(he, HE_z) = 0.0f;
            Hm<uint>(he, HE_type) = 1;                  // dword store: type 1, font 0, alignOrg 0, alignScreen 0
            Hm<uint>(he, HE_color) = 0xffffffff;
            Hm<float>(he, HE_sort) = 0.0f;
            Hm<float>(he, HE_fontScale) = 1.0f;         // [00c6bca8]
            Hm<int>(he, GHE_archived) = 1;
            Hm<float>(he, HE_fromFontScale) = 0.0f;
            Hm<float>(he, HE_fromX) = 0.0f;
            Hm<float>(he, HE_fromY) = 0.0f;
            Hm<uint>(he, HE_fromAlignOrg) = 0xff000000; // fromAlignOrg 0, fromAlignScreen 0, soundID 0, ui3dWindow 0xff
            Hm<float>(he, HE_value) = 0.0f;
            Hm<int>(he, GHE_clientNum) = clientNum;
            Hm<int>(he, GHE_team) = team;
            return he;
        }
        return 0;
    }

    // ===== t6mp 0082ca20: HudElem_SetDefaults(he) (server 00595770) =====
    // (in eax). Not the same member set as HudElem_Alloc: width / height / fromWidth / fromHeight / scaleTime go to 0
    // by word stores, ui3dWindow = 0xff, soundID = 0, materialIndex = 0; offscreenMaterialIdx and the redact decay times
    // keep their values.
    void HudElem_SetDefaults(uint he)
    {
        Hm<short>(he, HE_targetEntNum) = 0x3ff;
        Hm<uint>(he, HE_color) = 0xffffffff;
        Hm<byte>(he, HE_ui3dWindow) = 0xff;
        Hm<short>(he, HE_fadeTime) = 0;
        Hm<short>(he, HE_label) = 0;
        Hm<short>(he, HE_fxLetterTime) = 0;
        Hm<short>(he, HE_fxDecayStartTime) = 0;
        Hm<short>(he, HE_fxDecayDuration) = 0;
        Hm<short>(he, HE_moveTime) = 0;
        Hm<short>(he, HE_fontScaleTime) = 0;
        Hm<float>(he, HE_x) = 0.0f;
        Hm<float>(he, HE_y) = 0.0f;
        Hm<float>(he, HE_z) = 0.0f;
        Hm<uint>(he, HE_type) = 1;
        Hm<uint>(he, HE_glowColor) = 0;
        Hm<uint>(he, HE_fromColor) = 0;
        Hm<int>(he, HE_fadeStartTime) = 0;
        Hm<float>(he, HE_sort) = 0.0f;
        Hm<uint>(he, HE_flags) = 0;
        Hm<int>(he, HE_fxBirthTime) = 0;
        Hm<byte>(he, HE_soundID) = 0;
        Hm<int>(he, HE_moveStartTime) = 0;
        Hm<float>(he, HE_fontScale) = 1.0f;
        Hm<int>(he, GHE_archived) = 1;
        Hm<float>(he, HE_fromFontScale) = 0.0f;
        Hm<int>(he, HE_fontScaleStartTime) = 0;
        Hm<short>(he, HE_width) = 0;
        Hm<short>(he, HE_height) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<short>(he, HE_fromWidth) = 0;
        Hm<short>(he, HE_fromHeight) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<short>(he, HE_text) = 0;
    }

    // ===== t6mp 00495670: Scr_FreeHudElemConstStrings(he) (server 00597100) =====
    // Every table entry of type F_STRING (5) is Scr_SetString(he + ofs, 0). (No hud elem field has that type in t6mp.)
    void Scr_FreeHudElemConstStrings(uint he)
    {
        foreach (T6FieldEntry f in GameFields.HudElemFields)
        {
            if ((fieldtype_t)f.Words[3] == fieldtype_t.F_STRING)
                sl.Scr_SetString(ref mem.U16(he + f.Words[1]), 0);
        }
    }

    // ===== t6mp 005276f0: HudElem_Destroy(he) (inlined in the server's HECmd_Destroy 00598470) =====
    // The "death" notify of the elem's object (Scr_NotifyNum 004f6260: class 1), its const strings freed, the object
    // freed (Scr_FreeEntityNum 004a0c00, class 1). The caller clears elem.type.
    void HudElem_Destroy(uint he)
    {
        int entnum = (int)((he - HudElemsAddress) / HUDELEM_SIZE);
        GscVm.Scr_NotifyNum(inst, entnum, 1, scr_const["death"], 0);
        Scr_FreeHudElemConstStrings(he);
        GscVariable.Scr_FreeEntityNum(inst, entnum, 1);
    }

    // ===== t6mp 004a5660: HudElem_DestroyAll (server 005959c0) =====
    // Every live elem is destroyed (type cleared), then the whole array is zeroed. G2: call where retail does
    // (t6mp callers 0040dd00 / 0040dfc0 / 0041f150: the game shutdown / restart paths).
    public void HudElem_DestroyAll()
    {
        for (int i = 0; i < MAX_HUDELEMS; ++i)
        {
            uint he = HudElem(i);
            if (Hm<byte>(he, HE_type) == 0)
                continue;
            HudElem_Destroy(he);
            Hm<byte>(he, HE_type) = 0;
        }
        mem.Clear(HudElemsAddress, HUDELEMS_BYTES);
    }

    // ===== t6mp 00701090: HudElem_ClientDisconnect(ent) (server 00595930) =====
    // Every live elem whose clientNum is the entity's number is destroyed. G2: call from ClientDisconnect
    // (t6mp caller 0040dd00 region: the client's disconnect).
    public void HudElem_ClientDisconnect(uint ent)
    {
        int number = mem.I32(ent + GE.s_number);
        for (int i = 0; i < MAX_HUDELEMS; ++i)
        {
            uint he = HudElem(i);
            if (Hm<byte>(he, HE_type) == 0 || Hm<int>(he, GHE_clientNum) != number)
                continue;
            HudElem_Destroy(he);
            Hm<byte>(he, HE_type) = 0;
        }
    }

    // ===== t6mp 00553da0: BG_LerpHudColors(he, time, out) (server: inlined in HECmd_FadeOverTime) =====
    // The shared transcription (LuiCodBgHudElem, also the cgame's) over this hud elem's members.
    void BG_LerpHudColors(uint he, int time, uint outColor) =>
        mem.U32(outColor) = T6.Content.LuiCod.LuiCodBgHudElem.BG_LerpHudColors(
            Hm<short>(he, HE_fadeTime), Hm<int>(he, HE_fadeStartTime), Hm<uint>(he, HE_color), Hm<uint>(he, HE_fromColor), time);

    // ===== t6mp 00471c40: the font scale lerp (he, time, out) (server: inlined in HECmd_ChangeFontScaleOverTime) =====
    void BG_LerpHudFontScale(uint he, int time, uint outScale) =>
        mem.F32(outScale) = T6.Content.LuiCod.LuiCodBgHudElem.BG_LerpHudFontScale(
            Hm<short>(he, HE_fontScaleTime), Hm<int>(he, HE_fontScaleStartTime), Hm<float>(he, HE_fontScale),
            Hm<float>(he, HE_fromFontScale), time);

    // ===== t6mp 004231f0: Scr_GetGameTypeNameForScript(name) =====
    // Whether the gametype list (t6mp 02427830, 0x84 per entry, name first; GScr_LoadGameTypeList 0085a750 reads the
    // rawfile maps/mp/gametypes/_gametypes.txt, one lowercase name per token, at most 32) holds the name
    // (I_stricmp). The port parses the names on first use.
    List<string>? gametypeList_;

    bool Scr_GetGameTypeNameForScript(string name)
    {
        if (gametypeList_ == null)
        {
            // ===== t6mp 0085a750 (names only): the rawfile's tokens (Com_Parse 006797a0) =====
            gametypeList_ = [];
            var text = new BgCharPtr(Scr_GetSourceFile_FastFile("maps/mp/gametypes/_gametypes.txt"), 0);
            BgParse.Com_BeginParseSession(B("GScr_LoadGameTypeList"));
            try
            {
                byte[] token = BgParse.Com_Parse(ref text).Token.ToArray();
                while (!text.IsNull && gametypeList_.Count < 32)
                {
                    gametypeList_.Add(S(token).ToLowerInvariant());
                    token = BgParse.Com_Parse(ref text).Token.ToArray();
                }
            }
            finally
            {
                BgParse.Com_EndParseSession();
            }
        }
        return gametypeList_.Any(g => string.Equals(g, name, StringComparison.OrdinalIgnoreCase));
    }

    // ===== t6mp 00485f50: SV_MapExists(name) =====
    // "maps/mp/%s.d3dbsp" of the lowercased name (Com_GetBspFilename 006ad120), FS_ReadFile(name, NULL) >= 0
    // (00677160: the file system's FS_FOpenFileRead 0045c350). The port has no file system: loud trap.
    bool SV_MapExists(string name) =>
        throw Trap(0x00677160, $"SV_MapExists(\"{name}\"): FS_ReadFile of maps/mp/{name.ToLowerInvariant()}.d3dbsp (the file system is not ported)");

    // =====================================================================================================
    // Registration
    // =====================================================================================================

    void RegisterHudElems()
    {
        // The six constructors. newclienthudelem and newdamageindicatorhudelem share 005328b0.
        Fn(0x00495cf0, g => g.GScr_NewHudElem());
        Fn(0x005328b0, g => g.GScr_NewClientHudElem());
        Fn(0x004e2f40, g => g.GScr_NewTeamHudElem());
        Fn(0x005aaea0, g => g.GScr_NewScoreHudElem());
        Fn(0x0042fe20, g => GscVm.Scr_Error(g.inst, "Debug hudelems are not built into this exe", false));  // GScr_NewDebugHudElem

        RegisterHudElemMethods();
    }

    // ===== t6mp 00495cf0: GScr_NewHudElem (server 00597190) =====
    void GScr_NewHudElem()
    {
        uint he = HudElem_Alloc(0x3ff, 0);
        if (he == 0)
            GscVm.Scr_Error(inst, "out of hudelems", false);
        Scr_AddHudElem(he);
    }

    // ===== t6mp 005328b0: GScr_NewClientHudElem / GScr_NewDamageIndicatorHudElem (server 00597220) =====
    void GScr_NewClientHudElem()
    {
        uint ent = Scr_GetEntity(0);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_ParamError(inst, 0, "not a client");
        uint he = HudElem_Alloc(mem.I32(ent + GE.s_number), 0);
        if (he == 0)
            GscVm.Scr_Error(inst, "out of hudelems", false);
        Scr_AddHudElem(he);
    }

    // ===== t6mp 004e2f40: GScr_NewTeamHudElem (server 00597340) =====
    void GScr_NewTeamHudElem()
    {
        int team = Scr_GetTeam(0);
        uint he = HudElem_Alloc(0x3ff, team);
        if (he == 0)
            GscVm.Scr_Error(inst, "out of hudelems", false);
        Scr_AddHudElem(he);
    }

    // ===== t6mp 005aaea0: GScr_NewScoreHudElem (server 005972c0) =====
    // Unlike the others there is no out-of-hudelems test: t6mp stores the type through the (NULL) result.
    void GScr_NewScoreHudElem()
    {
        uint ent = Scr_GetEntity(0);
        if (mem.U32(ent + GE.client) == 0)
            GscVm.Scr_ParamError(inst, 0, "not a client");
        uint he = HudElem_Alloc(mem.I32(ent + GE.s_number), 0);
        if (he == 0)
            throw Trap(0x005aaed2, "newscorehudelem: out of hudelems (retail writes elem.type through NULL)");
        Hm<byte>(he, HE_type) = HE_TYPE_SCORE;
        Scr_AddHudElem(he);
    }
}
