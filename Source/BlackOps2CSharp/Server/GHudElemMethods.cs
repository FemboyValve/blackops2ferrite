using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: the HudElem script methods (GscBuiltins.hudelem_methods, t6mp 00c741b8), transcribed from t6mp 0082e070..0082f2e3
// (+ gettextwidth 004c1f30). Every handler starts with the class test (entref classnum 1, else Scr_ObjectError "not a
// hud element": GHud.cs HudElemOfEntref). Parameter errors are Scr_ParamError(0, index, text) (t6mp 00645aa0; the
// error_index is index + 1), plain errors Scr_Error (005bf5e0). Docs/T6HudPort.md.
// ============================================================================

internal sealed partial class T6ServerGame
{
    static void HudMethod(uint address, Action<T6ServerGame, scr_entref_t> body) => Method(address, body);

    void RegisterHudElemMethods()
    {
        HudMethod(0x0082e440, (g, e) => g.HECmd_SetText(e));
        HudMethod(0x0082e070, (g, e) => g.HECmd_ClearAllTextAfterHudElem(e));
        HudMethod(0x0082e4f0, (g, e) => g.HECmd_SetMaterial(e));
        HudMethod(0x0082e600, (g, e) => g.HECmd_SetTargetEnt(e));
        HudMethod(0x0082e0f0, (g, e) => g.Hm<short>(g.HudElemOfEntref(e), HE_targetEntNum) = 0x3ff);          // HECmd_ClearTargetEnt
        HudMethod(0x0082e930, (g, e) => g.HECmd_SetTimer_Internal(e, HE_TYPE_TIMER_DOWN));
        HudMethod(0x0082e950, (g, e) => g.HECmd_SetTimer_Internal(e, HE_TYPE_TIMER_UP));
        HudMethod(0x0082e970, (g, e) => g.HECmd_SetTimer_Internal(e, HE_TYPE_TENTHS_TIMER_DOWN));
        HudMethod(0x0082e990, (g, e) => g.HECmd_SetTimer_Internal(e, HE_TYPE_TENTHS_TIMER_UP));
        HudMethod(0x0082e9b0, (g, e) => g.HECmd_SetClock_Internal(e, HE_TYPE_CLOCK_DOWN));
        HudMethod(0x0082e9d0, (g, e) => g.HECmd_SetClock_Internal(e, HE_TYPE_CLOCK_UP));
        HudMethod(0x0082e140, (g, e) => g.HECmd_SetValue(e));
        HudMethod(0x0082e9f0, (g, e) => g.HECmd_SetWaypoint(e));
        HudMethod(0x0082eb00, (g, e) => g.HECmd_FadeOverTime(e));
        HudMethod(0x0082ece0, (g, e) => g.HECmd_ScaleOverTime(e));
        HudMethod(0x0082edf0, (g, e) => g.HECmd_MoveOverTime(e));
        HudMethod(0x0082e1d0, (g, e) => g.HudElem_SetDefaults(g.HudElemOfEntref(e)));                          // HECmd_Reset
        HudMethod(0x0082e210, (g, e) => g.HECmd_Destroy(e));
        HudMethod(0x0082eef0, (g, e) => g.HECmd_SetPulseFX(e));
        HudMethod(0x0082f020, (g, e) => g.HECmd_SetFxTimes(e, 0x800));                               // SetCOD7DecodeFX
        HudMethod(0x0082f100, (g, e) => g.HECmd_SetRedactFX(e));
        HudMethod(0x0082f210, (g, e) => g.HECmd_SetFxTimes(e, 0x4000));                              // SetTypewriterFX
        HudMethod(0x004c1f30, (g, e) => g.HECmd_GetTextWidth(e));
        HudMethod(0x0082eab0, (g, e) => g.HECmd_SetPerks(e));
        HudMethod(0x0082e260, (g, e) => g.HECmd_SetPlayerNameString(e));
        HudMethod(0x0082e3a0, (g, e) => g.HECmd_SetMapNameString(e));
        HudMethod(0x0082e2f0, (g, e) => g.HECmd_SetGameTypeString(e));
        HudMethod(0x0082ebf0, (g, e) => g.HECmd_ChangeFontScaleOverTime(e));
        // setwargamedata is the shared empty stub 00909e90 (rpc / logstring / bbprint / the file builtins): registered
        // once per kind by whoever gets there first.
        if (!GscNatives.IsRegistered(0x00909e90, method: true))
            Method(0x00909e90, (g, e) => { });
    }

    // ---- the state resets the setters share ----

    /// <summary>The members HECmd_SetText / SetValue / SetPlayerNameString / SetMapNameString / SetGameTypeString /
    /// SetMaterial / the timers write to zero before they set their own (each function's own store list is spelled out
    /// at the function; this is the common core of the text-like types).</summary>
    void HudClearScaleAndSource(uint he)
    {
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<short>(he, HE_fromAlignOrg) = 0;     // fromAlignOrg + fromAlignScreen (word at +0x76)
        Hm<short>(he, HE_fromWidth) = 0;
        Hm<short>(he, HE_fromHeight) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
    }

    // ===== t6mp 0082e440: HECmd_SetText (server 005974e0) =====
    // width / height / scaleTime 0, materialIndex 0, the from members 0, time / duration 0, value 0, text 0; then the
    // message (Scr_ConstructMessageString 00475cb0 over the parameters 0 .. count - 1, context "Hud Elem String", 0x400),
    // type = 1 and text = G_LocalizedStringIndex.
    void HECmd_SetText(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        Hm<int>(he, HE_width) = 0;                  // width + height
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        HudClearScaleAndSource(he);
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<short>(he, HE_text) = 0;
        string text = Scr_ConstructMessageString(0, (int)inst.gScrVmPub.outparamcount - 1, "Hud Elem String", 0x400);
        Hm<byte>(he, HE_type) = HE_TYPE_TEXT;
        Hm<short>(he, HE_text) = (short)G_LocalizedStringIndex(text);
    }

    // ===== t6mp 0082e070: HECmd_ClearAllTextAfterHudElem (server 005975a0) =====
    // A text-less elem is the error "Hud elem doesn't reference any text.  Make sure to call setText before using
    // clearAllTextAfterHudElem."; else configstrings (text + 1 + 0x1e8) .. 999 are set to "" (when text + 1 < 0x200).
    void HECmd_ClearAllTextAfterHudElem(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        if (Hm<short>(he, HE_text) == 0)
            GscVm.Scr_Error(inst, "Hud elem doesn't reference any text.  Make sure to call setText before using clearAllTextAfterHudElem.", false);
        int next = Hm<short>(he, HE_text) + 1;
        if (next < 0x200)
        {
            int index = next + 0x1e8;
            do
            {
                SV_SetConfigstring(index, "");
                ++index;
            }
            while (index < 1000);
        }
    }

    // ===== t6mp 0082e4f0: HECmd_SetMaterial (server 00597640) =====
    // 1 or 3 parameters (else Scr_Error "USAGE: ..."); the material (G_MaterialIndex), width / height (negative:
    // "width %i < 0" / "height %i < 0", parameter errors 1 / 2).
    void HECmd_SetMaterial(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        uint count = inst.gScrVmPub.outparamcount;
        if (count != 1 && count != 3)
            GscVm.Scr_Error(inst, "USAGE: <hudelem> setShader(\"materialname\"[, optional_width, optional_height]);", false);
        int material = G_MaterialIndex(ParamString(0));
        int width = 0, height = 0;
        if (count != 1)
        {
            width = GscVm.Scr_GetInt(inst, 1);
            if (width < 0)
                GscVm.Scr_ParamError(inst, 1, $"width {width} < 0");
            height = GscVm.Scr_GetInt(inst, 2);
            if (height < 0)
                GscVm.Scr_ParamError(inst, 2, $"height {height} < 0");
        }
        Hm<short>(he, HE_height) = (short)height;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<short>(he, HE_width) = (short)width;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<int>(he, HE_fromWidth) = 0;              // fromWidth + fromHeight
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<short>(he, HE_text) = 0;
        Hm<byte>(he, HE_type) = HE_TYPE_MATERIAL;
        Hm<byte>(he, HE_materialIndex) = (byte)material;
    }

    // ===== t6mp 0082e600: HECmd_SetTargetEnt (server 005977d0) =====
    // targetEntNum = the entity's number. (t6mp also calls 005846f0 with the entity's s.weapon, a read of the weapon
    // table entry whose result is dropped.)
    void HECmd_SetTargetEnt(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        uint ent = Scr_GetEntity(0);
        Hm<short>(he, HE_targetEntNum) = mem.I16(ent + GE.s_number);
    }

    // ===== t6mp 0082e650: HECmd_SetTimer_Internal(entref, type) (server 005978b0) =====
    // time = (int)((double)(float)(Scr_GetFloat(0) * 1000) + 0.49999999) by x87 fmul / fstp dword / fadd / fistp;
    // time <= 0 (any type but the count-up 10) is the parameter error "time %g should be > 0" (the float of ms * 0.001).
    void HECmd_SetTimer_Internal(scr_entref_t entref, byte type)
    {
        uint he = HudElemOfEntref(entref);
        double v = GscVm.Scr_GetFloat(inst, 0);
        int ms = X87Fistp((double)(float)(v * 1000.0) + HalfMinusEpsilon);
        if (ms <= 0 && type != HE_TYPE_TIMER_UP)
            GscVm.Scr_ParamError(inst, 0, $"time {GscCrt.FormatG((float)ms * 0.001f)} should be > 0");
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<int>(he, HE_width) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<int>(he, HE_fromWidth) = 0;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<short>(he, HE_text) = 0;
        Hm<byte>(he, HE_type) = type;
        Hm<int>(he, HE_time) = level_time + ms;
    }

    // ===== t6mp 0082e740: HECmd_SetClock_Internal(entref, type) (server 005979e0) =====
    // time and duration as the timers (the count-up type 14 may have time <= 0; duration must be > 0: "duration %g
    // should be > 0", parameter error 1), the material (parameter 2), and with 5 parameters width / height ("width %i
    // < 0" parameter 3, "height %i < 0" parameter 4).
    void HECmd_SetClock_Internal(scr_entref_t entref, byte type)
    {
        uint he = HudElemOfEntref(entref);
        uint count = inst.gScrVmPub.outparamcount;
        int ms = X87Fistp((double)(float)(GscVm.Scr_GetFloat(inst, 0) * 1000.0) + HalfMinusEpsilon);
        if (ms <= 0 && type != HE_TYPE_CLOCK_UP)
            GscVm.Scr_ParamError(inst, 0, $"time {GscCrt.FormatG((float)ms * 0.001f)} should be > 0");
        int duration = X87Fistp((double)(float)(GscVm.Scr_GetFloat(inst, 1) * 1000.0) + HalfMinusEpsilon);
        if (duration <= 0)
            GscVm.Scr_ParamError(inst, 1, $"duration {GscCrt.FormatG((float)duration * 0.001f)} should be > 0");
        int material = G_MaterialIndex(ParamString(2));
        int width = 0, height = 0;
        if (count != 3)
        {
            width = GscVm.Scr_GetInt(inst, 3);
            if (width < 0)
                GscVm.Scr_ParamError(inst, 3, $"width {width} < 0");
            height = GscVm.Scr_GetInt(inst, 4);
            if (height < 0)
                GscVm.Scr_ParamError(inst, 4, $"height {height} < 0");
        }
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<byte>(he, HE_type) = type;
        Hm<int>(he, HE_time) = level_time + ms;
        Hm<short>(he, HE_height) = (short)height;
        Hm<short>(he, HE_width) = (short)width;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_fromWidth) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<short>(he, HE_text) = 0;
        Hm<int>(he, HE_duration) = duration;
        Hm<byte>(he, HE_materialIndex) = (byte)material;
    }

    // ===== t6mp 0082e140: HECmd_SetValue (server 00597d20) =====
    // The value is the float of Scr_GetFloat(0) (fstp dword); a score elem (type 7) keeps its type, any other becomes 2.
    void HECmd_SetValue(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        float value = (float)GscVm.Scr_GetFloat(inst, 0);
        Hm<float>(he, HE_value) = 0.0f;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<int>(he, HE_width) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_fromWidth) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<short>(he, HE_text) = 0;
        Hm<float>(he, HE_value) = value;
        if (Hm<byte>(he, HE_type) != HE_TYPE_SCORE)
            Hm<byte>(he, HE_type) = HE_TYPE_VALUE;
    }

    // ===== t6mp 0082e9f0: HECmd_SetWaypoint (server 00597dd0) =====
    // type 15, value = (float)Scr_GetInt(0); 1 parameter: offscreenMaterialIdx 0; more: the offscreen material (a
    // non-empty name), time (parameter 2), flag 0x1000 (parameter 3 nonzero).
    void HECmd_SetWaypoint(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        int count = (int)inst.gScrVmPub.outparamcount;
        int id = GscVm.Scr_GetInt(inst, 0);
        Hm<byte>(he, HE_type) = HE_TYPE_WAYPOINT;
        Hm<float>(he, HE_value) = (float)id;
        if (count == 1)
        {
            Hm<byte>(he, HE_offscreenMaterialIdx) = 0;
            return;
        }
        if (count >= 2)
        {
            string name = ParamString(1);
            if (name.Length != 0)
                Hm<byte>(he, HE_offscreenMaterialIdx) = (byte)G_MaterialIndex(name);
        }
        if (count >= 3)
            Hm<int>(he, HE_time) = GscVm.Scr_GetInt(inst, 2);
        if (count >= 4 && GscVm.Scr_GetInt(inst, 3) != 0)
            Hm<uint>(he, HE_flags) |= 0x1000;
    }

    // ---- the over-time setters: "<what> time" limits (0 < t <= 60), the time word = (int)((double)(float t * 1000f) + 2^-30) ----

    /// <summary>Scr_GetFloat(0) as the over-time builtins take it: x87 fst dword (the float), fcompi against 0 (a NaN
    /// passes): v &lt;= 0 is "&lt;what&gt; %g &lt;= 0", comiss against 60 (a NaN passes): t &gt; 60 is "&lt;what&gt; %g &gt; 60"
    /// (parameter error 0 each; %g of the float).</summary>
    float HudOverTime(string what)
    {
        double v = GscVm.Scr_GetFloat(inst, 0);
        float t = (float)v;
        if (!(0.0 < v) && !double.IsNaN(v))
            GscVm.Scr_ParamError(inst, 0, $"{what} {GscCrt.FormatG(t)} <= 0");
        else if (t > 60.0f)
            GscVm.Scr_ParamError(inst, 0, $"{what} {GscCrt.FormatG(t)} > 60");
        return t;
    }

    /// <summary>The time word: mulss t * 1000, x87 fld float + fadd 2^-30 + fistp, the low 16 bits.</summary>
    static short HudOverTimeWord(float t) => (short)X87Fistp((double)(t * 1000.0f) + Epsilon2m30);

    // ===== t6mp 0082eb00: HECmd_FadeOverTime (server 00597f30) =====
    void HECmd_FadeOverTime(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        float t = HudOverTime("fade time");
        BG_LerpHudColors(he, level_time, he + HE_fromColor);
        Hm<int>(he, HE_fadeStartTime) = level_time;
        Hm<short>(he, HE_fadeTime) = HudOverTimeWord(t);
    }

    // ===== t6mp 0082ebf0: HECmd_ChangeFontScaleOverTime (server 00598050) =====
    // (its limits read "scale time")
    void HECmd_ChangeFontScaleOverTime(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        float t = HudOverTime("scale time");
        BG_LerpHudFontScale(he, level_time, he + HE_fromFontScale);
        Hm<int>(he, HE_fontScaleStartTime) = level_time;
        Hm<short>(he, HE_fontScaleTime) = HudOverTimeWord(t);
    }

    // ===== t6mp 0082ece0: HECmd_ScaleOverTime (server 005981b0) =====
    void HECmd_ScaleOverTime(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        float t = HudOverTime("scale time");
        int width = GscVm.Scr_GetInt(inst, 1);
        int height = GscVm.Scr_GetInt(inst, 2);
        Hm<int>(he, HE_scaleStartTime) = level_time;
        Hm<short>(he, HE_scaleTime) = HudOverTimeWord(t);
        short oldWidth = Hm<short>(he, HE_width);
        short oldHeight = Hm<short>(he, HE_height);
        Hm<short>(he, HE_width) = (short)width;
        Hm<short>(he, HE_fromWidth) = oldWidth;
        Hm<short>(he, HE_fromHeight) = oldHeight;
        Hm<short>(he, HE_height) = (short)height;
    }

    // ===== t6mp 0082edf0: HECmd_MoveOverTime (server 005982f0) =====
    void HECmd_MoveOverTime(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        float t = HudOverTime("move time");
        Hm<int>(he, HE_moveStartTime) = level_time;
        Hm<float>(he, HE_fromX) = Hm<float>(he, HE_x);
        Hm<float>(he, HE_fromY) = Hm<float>(he, HE_y);
        Hm<short>(he, HE_moveTime) = HudOverTimeWord(t);
        Hm<byte>(he, HE_fromAlignOrg) = Hm<byte>(he, HE_alignOrg);
        Hm<byte>(he, HE_fromAlignScreen) = Hm<byte>(he, HE_alignScreen);
    }

    // ===== t6mp 0082e210: HECmd_Destroy (server 00598470) =====
    // HudElem_Destroy (005276f0: "death" notify, const strings, the object), then elem.type = 0.
    void HECmd_Destroy(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        HudElem_Destroy(he);
        Hm<byte>(he, HE_type) = 0;
    }

    // ---- the fx time setters ----

    /// <summary>A "Time (%i) must be greater than zero." parameter (negative: parameter error index).</summary>
    int HudFxTime(uint index)
    {
        int v = GscVm.Scr_GetInt(inst, index);
        if (v < 0)
            GscVm.Scr_ParamError(inst, index, $"Time ({v}) must be greater than zero.");
        return v;
    }

    // ===== t6mp 0082f020 / 0082f210: HECmd_SetCOD7DecodeFX (server 00598990) / HECmd_SetTypewriterFX (00598c50) =====
    // flags |= bit, fxBirthTime = level.time, then letterTime / decayStartTime / decayDuration from the parameters 0..2
    // (each stored after its own check).
    void HECmd_SetFxTimes(scr_entref_t entref, uint flag)
    {
        uint he = HudElemOfEntref(entref);
        Hm<uint>(he, HE_flags) |= flag;
        Hm<int>(he, HE_fxBirthTime) = level_time;
        Hm<short>(he, HE_fxLetterTime) = (short)HudFxTime(0);
        Hm<short>(he, HE_fxDecayStartTime) = (short)HudFxTime(1);
        Hm<short>(he, HE_fxDecayDuration) = (short)HudFxTime(2);
    }

    // ===== t6mp 0082f100: HECmd_SetRedactFX (server 00598ad0) =====
    // flags |= 0x80, fxBirthTime, decayStartTime / decayDuration / redactDecayStartTime / redactDecayDuration (0..3).
    void HECmd_SetRedactFX(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        Hm<uint>(he, HE_flags) |= 0x80;
        Hm<int>(he, HE_fxBirthTime) = level_time;
        Hm<short>(he, HE_fxDecayStartTime) = (short)HudFxTime(0);
        Hm<short>(he, HE_fxDecayDuration) = (short)HudFxTime(1);
        Hm<short>(he, HE_fxRedactDecayStartTime) = (short)HudFxTime(2);
        Hm<short>(he, HE_fxRedactDecayDuration) = (short)HudFxTime(3);
    }

    // ===== t6mp 0082eef0: HECmd_SetPulseFX (server 005987f0) =====
    // fxBirthTime = level.time; letterTime / decayStartTime / decayDuration (0..2); a non-client elem (clientNum
    // 0x3ff) is Scr_Error "SetPulseFX called on a non-client entity hud element\n"; else the client's
    // ps.hudElemLastAssignedSoundID advances in 1..31 (wrapping to 1) and is the elem's soundID.
    void HECmd_SetPulseFX(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        Hm<int>(he, HE_fxBirthTime) = level_time;
        Hm<short>(he, HE_fxLetterTime) = (short)HudFxTime(0);
        Hm<short>(he, HE_fxDecayStartTime) = (short)HudFxTime(1);
        Hm<short>(he, HE_fxDecayDuration) = (short)HudFxTime(2);
        int clientNum = Hm<int>(he, GHE_clientNum);
        if (clientNum == 0x3ff)
        {
            GscVm.Scr_Error(inst, "SetPulseFX called on a non-client entity hud element\n", false);
            return;
        }
        uint soundId = LevelU32(GL.level_locals_t.clients) + (uint)clientNum * T6GameMemory.GCLIENT_SIZE + GL.playerState_s.hudElemLastAssignedSoundID;
        int next = (mem.I32(soundId) + 1) & unchecked((int)0x8000001f);
        if (next < 0)
            next = ((next - 1) | unchecked((int)0xffffffe0)) + 1;
        mem.I32(soundId) = next;
        if (next == 0)
            mem.I32(soundId) = 1;
        Hm<byte>(he, HE_soundID) = (byte)mem.I32(soundId);
    }

    // ===== t6mp 0082eab0: HECmd_SetPerks (server 00597ec0) =====
    // type 16 (stored first), targetEntNum = the entity's number.
    void HECmd_SetPerks(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        Hm<byte>(he, HE_type) = HE_TYPE_PERKS;
        uint ent = Scr_GetEntity(0);
        Hm<short>(he, HE_targetEntNum) = mem.I16(ent + GE.s_number);
    }

    // ===== t6mp 0082e260: HECmd_SetPlayerNameString (server 00598510) =====
    // (t6mp has no Com_Printf for a NULL / non-client entity: it returns; the reference prints.) type 3, value = the
    // entity number as a float.
    void HECmd_SetPlayerNameString(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        uint ent = Scr_GetEntity(0);
        if (ent == 0 || mem.U32(ent + GE.client) == 0)
            return;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<int>(he, HE_width) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_fromWidth) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<short>(he, HE_text) = 0;
        Hm<byte>(he, HE_type) = HE_TYPE_PLAYERNAME;
        Hm<float>(he, HE_value) = mem.I32(ent + GE.s_number);
    }

    // ===== t6mp 0082e2f0: HECmd_SetGameTypeString (server 005985f0) =====
    // A gametype in the list (Scr_GetGameTypeNameForScript 004231f0): configstring 0x14 = the name, type 5, value 20.0
    // [00c4bae0]; otherwise nothing (t6mp prints nothing; the reference prints "Invalid gametype").
    void HECmd_SetGameTypeString(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        string name = ParamString(0);
        if (!Scr_GetGameTypeNameForScript(name))
            return;
        SV_SetConfigstring(0x14, name);
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<int>(he, HE_fromWidth) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_width) = 0;
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<short>(he, HE_text) = 0;
        Hm<byte>(he, HE_type) = HE_TYPE_GAMETYPE;
        Hm<float>(he, HE_value) = 20.0f;
    }

    // ===== t6mp 0082e3a0: HECmd_SetMapNameString (server 005986f0) =====
    // A map that exists (SV_MapExists 00485f50): configstring 0x13 = the name, type 4; otherwise nothing.
    void HECmd_SetMapNameString(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        string name = ParamString(0);
        if (!SV_MapExists(name))
            return;
        SV_SetConfigstring(0x13, name);
        Hm<int>(he, HE_width) = 0;
        Hm<byte>(he, HE_materialIndex) = 0;
        Hm<float>(he, HE_fromX) = 0.0f;
        Hm<float>(he, HE_fromY) = 0.0f;
        Hm<short>(he, HE_fromAlignOrg) = 0;
        Hm<int>(he, HE_fromWidth) = 0;
        Hm<int>(he, HE_scaleStartTime) = 0;
        Hm<int>(he, HE_time) = 0;
        Hm<int>(he, HE_duration) = 0;
        Hm<float>(he, HE_value) = 0.0f;
        Hm<short>(he, HE_scaleTime) = 0;
        Hm<short>(he, HE_text) = 0;
        Hm<byte>(he, HE_type) = HE_TYPE_MAPNAME;
    }

    // ===== t6mp 004c1f30: HECmd_GetTextWidth (server 00598d90) =====
    // A non-text elem is Scr_Error "GetTextWidth called on a non text type hud elem". The width: the configstring
    // (text + 0x1e8, 0x80 bytes) localized (SEH_LocalizeTextMessage 0047a240), the default font for the scale
    // (UI_GetFontHandleDefault 004ae590) and the renderer's text width (00434570) / 2.
    void HECmd_GetTextWidth(scr_entref_t entref)
    {
        uint he = HudElemOfEntref(entref);
        if (Hm<byte>(he, HE_type) != HE_TYPE_TEXT)
            GscVm.Scr_Error(inst, "GetTextWidth called on a non text type hud elem", false);
        throw Trap(0x00434570, "gettextwidth: the font system's text width (R_TextWidth / UI fonts) is not available to the server game");
    }
}
