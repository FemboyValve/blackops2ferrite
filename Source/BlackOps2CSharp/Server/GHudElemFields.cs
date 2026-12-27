using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: the hud elem script fields. The field table is t6mp 00c73d58 (stride 0x24: name, constId, ofs, size, type, mask,
// shift, setter, getter; GameFields.HudElemFields words 0..7 after the name). The VM's field access reaches
// Hud_GetObjectField (Scr_GetObjectField class 1 -> Scr_GetHudElemField 006644a0) and Hud_SetObjectField (class 1 ->
// 00554360, the setter dispatch); an entry with a callback runs the transcription registered under its t6mp address,
// else the generic accessors (GScr_GetGenericField 006af070 / GScr_SetGenericField 007059d0).
// ============================================================================

internal sealed partial class T6ServerGame
{
    delegate void HudFieldFn(T6ServerGame g, uint he, int index);

    // word indices of a HudElemFields entry
    const int HF_ofs = 1, HF_size = 2, HF_type = 3, HF_mask = 4, HF_shift = 5, HF_setter = 6, HF_getter = 7;

    static uint HudFieldWord(int index, int word) => GameFields.HudElemFields[index].Words[word];

    /// <summary>The enum string tables of t6mp .data (read from the image): g_he_font 00d4d160, g_he_alignx 00d4d180,
    /// g_he_aligny 00d4d18c, g_he_textstyle 00d4d198, g_he_horzalign 00d4d1a4, g_he_vertalign 00d4d1d0.</summary>
    static readonly string[] g_he_font = ["default", "bigfixed", "smallfixed", "objective", "big", "small", "extrabig", "extrasmall"];
    static readonly string[] g_he_alignx = ["left", "center", "right"];
    static readonly string[] g_he_aligny = ["top", "middle", "bottom"];
    static readonly string[] g_he_textstyle = ["normal", "shadowed", "shadowedmore"];
    static readonly string[] g_he_horzalign =
        ["subleft", "left", "center", "right", "fullscreen", "noscale", "alignto640", "center_safearea", "user_left", "user_center", "user_right"];
    static readonly string[] g_he_vertalign =
        ["subtop", "top", "middle", "bottom", "fullscreen", "noscale", "alignto480", "center_safearea", "user_top", "user_center", "user_bottom"];

    // ---- the table-driven accessors the callbacks share (sign-extended read / truncating write by the entry's size) ----

    /// <summary>The field's current value: size 1 / 2 / 4 sign-extended, any other size 0 (the dec / dec / sub 2 ladders).</summary>
    int HudFieldRead(uint he, int index)
    {
        uint a = he + HudFieldWord(index, HF_ofs);
        return HudFieldWord(index, HF_size) switch
        {
            1 => (sbyte)mem.U8(a),
            2 => mem.I16(a),
            4 => mem.I32(a),
            _ => 0,
        };
    }

    /// <summary>SetField (t6mp 00436b70): a store of the entry's size; any other size stores nothing.</summary>
    void HudFieldWrite(uint he, int index, int value)
    {
        uint a = he + HudFieldWord(index, HF_ofs);
        switch (HudFieldWord(index, HF_size))
        {
            case 1: mem.U8(a) = (byte)value; break;
            case 2: mem.I16(a) = (short)value; break;
            case 4: mem.I32(a) = value; break;
        }
    }

    // ===== t6mp 0082cae0: HudElem_SetEnumString(he, entry, table, count) (server 00595a90) =====
    // The constant string against the table (I_stricmp 005b9a00); on a match the field is (old & ~(mask << shift)) |
    // (i << shift); otherwise the script error naming the field and listing the table (sprintf + strncat of " %s",
    // Scr_Error 005bf5e0).
    void HudElem_SetEnumString(uint he, int index, string[] table)
    {
        int old = HudFieldRead(he, index);
        string s = ParamString(0);
        int shift = (int)HudFieldWord(index, HF_shift);
        for (int i = 0; i < table.Length; ++i)
        {
            if (string.Equals(s, table[i], StringComparison.OrdinalIgnoreCase))
            {
                HudFieldWrite(he, index, (int)((uint)old & ~(HudFieldWord(index, HF_mask) << shift)) | (i << shift));
                return;
            }
        }
        string message = $"\"{s}\" is not a valid value for hudelem field \"{GameFields.HudElemFields[index].Name}\"\nShould be one of:";
        foreach (string entry in table)
            message += " " + entry;
        GscVm.Scr_Error(inst, message, false);
    }

    /// <summary>The enum getters (HudElem_GetFont / GetAlignX / ...): table[(value >> shift) & mask]; Scr_AddString.</summary>
    void HudElem_GetEnumString(uint he, int index, string[] table, uint tableAddress)
    {
        int value = HudFieldRead(he, index);
        uint i = (uint)(value >> (int)(HudFieldWord(index, HF_shift) & 0x1f)) & HudFieldWord(index, HF_mask);
        if (i >= table.Length)
            throw Trap(tableAddress, $"hudelem field \"{GameFields.HudElemFields[index].Name}\" reads enum entry {i} of {table.Length}");
        GscVm.Scr_AddString(inst, Z(table[i]));
    }

    /// <summary>The boolean flag setters (HudElem_SetFlag*): Scr_GetInt(0) nonzero sets the bit in the flags word the
    /// entry addresses, zero clears it (read-modify-write by the entry's size).</summary>
    void HudElem_SetFlagBit(uint he, int index, uint bit)
    {
        int value = GscVm.Scr_GetInt(inst, 0);
        int cur = HudFieldRead(he, index);
        HudFieldWrite(he, index, value == 0 ? (int)((uint)cur & ~bit) : (int)((uint)cur | bit));
    }

    /// <summary>The boolean flag getters: Scr_AddInt(flags &amp; bit ? 1 : 0).</summary>
    void HudElem_GetFlagBit(uint he, uint bit) =>
        GscVm.Scr_AddInt(inst, (Hm<uint>(he, HE_flags) & bit) != 0 ? 1 : 0);

    static HudFieldFn FlagSetter(uint bit) => (g, he, i) => g.HudElem_SetFlagBit(he, i, bit);
    static HudFieldFn FlagGetter(uint bit) => (g, he, i) => g.HudElem_GetFlagBit(he, bit);

    static HudFieldFn EnumSetter(string[] table) => (g, he, i) => g.HudElem_SetEnumString(he, i, table);
    static HudFieldFn EnumGetter(string[] table, uint address) => (g, he, i) => g.HudElem_GetEnumString(he, i, table, address);

    // The callbacks by their t6mp address (GameFields.HudElemFields words 6 / 7).
    static readonly Dictionary<uint, HudFieldFn> s_hudFieldFns = new()
    {
        // label: Scr_GetIString(0), G_LocalizedStringIndex, stored by the entry's size (getter: generic).
        [0x0082cc30] = (g, he, i) => g.HudFieldWrite(he, i, g.G_LocalizedStringIndex(S(GscVm.Scr_GetIString(g.inst, 0)))),
        // fontscale: > 0 required (an x87 compare that passes a NaN), capped at 4.2 (the double compare of the float).
        [0x0082dce0] = (g, he, i) => g.HudElem_SetFontScale(he),
        [0x0082dd60] = EnumSetter(g_he_font),
        [0x0082dd90] = EnumGetter(g_he_font, 0x00d4d160),
        [0x0082ddf0] = EnumSetter(g_he_alignx),
        [0x0082de20] = EnumGetter(g_he_alignx, 0x00d4d180),
        [0x0082de80] = EnumSetter(g_he_aligny),
        [0x0082deb0] = EnumGetter(g_he_aligny, 0x00d4d18c),
        [0x0082df10] = EnumSetter(g_he_horzalign),
        [0x0082df40] = EnumGetter(g_he_horzalign, 0x00d4d1a4),
        [0x0082dfa0] = EnumSetter(g_he_vertalign),
        [0x0082dfd0] = EnumGetter(g_he_vertalign, 0x00d4d1d0),
        // color / glowcolor: Scr_GetVector(0), each component HudColorByte, stored in r, g, b (alpha untouched).
        [0x0082d8a0] = (g, he, i) => g.HudElem_SetColorBytes(he, HE_color),
        [0x0082d9b0] = (g, he, i) => g.HudElem_GetColorBytes(he, HE_color),
        [0x0082dac0] = (g, he, i) => g.HudElem_SetColorBytes(he, HE_glowColor),
        [0x0082dbd0] = (g, he, i) => g.HudElem_GetColorBytes(he, HE_glowColor),
        // alpha / glowalpha: Scr_GetFloat(0) -> the alpha byte.
        [0x0082da10] = (g, he, i) => g.Hm<byte>(he, HE_color + 3) = HudAlphaByte(GscVm.Scr_GetFloat(g.inst, 0)),
        [0x0082da90] = (g, he, i) => GscVm.Scr_AddFloat(g.inst, (float)g.Hm<byte>(he, HE_color + 3) * 0.003921568859368563f),
        [0x0082dc30] = (g, he, i) => g.Hm<byte>(he, HE_glowColor + 3) = HudAlphaByte(GscVm.Scr_GetFloat(g.inst, 0)),
        [0x0082dcb0] = (g, he, i) => GscVm.Scr_AddFloat(g.inst, (float)g.Hm<byte>(he, HE_glowColor + 3) * 0.003921568859368563f),
        // archived: Scr_GetInt(0), stored by size (getter: generic).
        [0x0082d860] = (g, he, i) => g.HudFieldWrite(he, i, GscVm.Scr_GetInt(g.inst, 0)),
        // ui3dwindow: a byte store of Scr_GetInt(0) at +0x79; the getter AddInt of the signed byte.
        [0x0082e030] = (g, he, i) => g.Hm<byte>(he, HE_ui3dWindow) = (byte)GscVm.Scr_GetInt(g.inst, 0),
        [0x0082e050] = (g, he, i) => GscVm.Scr_AddInt(g.inst, g.Hm<sbyte>(he, HE_ui3dWindow)),
        // fontstyle3d: normal / shadowed / shadowedmore over flag bits 8 and 0x10.
        [0x0082cd50] = (g, he, i) => g.HudElem_SetFontStyle3d(he, i),
        [0x0082cf20] = (g, he, i) => g.HudElem_GetFontStyle3d(he),
        // the flag bits (flags word +0x4c)
        [0x0082cc80] = FlagSetter(0x1),       [0x0082cd20] = FlagGetter(0x1),        // foreground
        [0x0082d040] = FlagSetter(0x2),       [0x0082d0e0] = FlagGetter(0x2),        // hidewhendead
        [0x0082d110] = FlagSetter(0x40),      [0x0082d1b0] = FlagGetter(0x40),       // hidewheninkillcam
        [0x0082d1e0] = FlagSetter(0x200),     [0x0082d280] = FlagGetter(0x200),      // hidewhenindemo
        [0x0082d2b0] = FlagSetter(0x8000),    [0x0082d350] = FlagGetter(0x8000),     // immunetodemogamehudsettings
        [0x0082d380] = FlagSetter(0x10000),   [0x0082d420] = FlagGetter(0x10000),    // immunetodemofreecamera
        [0x0082d450] = FlagSetter(0x20000),   [0x0082d4f0] = FlagGetter(0x20000),    // showplayerteamhudelemtospectator
        [0x0082d520] = FlagSetter(0x400),     [0x0082d5c0] = FlagGetter(0x400),      // hidewhileremotecontrolling
        [0x0082d5f0] = FlagSetter(0x4),       [0x0082d690] = FlagGetter(0x4),        // hidewheninmenu
        [0x0082d6c0] = FlagSetter(0x2000),    [0x0082d760] = FlagGetter(0x2000),     // hidewheninscope
        [0x0082d790] = FlagSetter(0x100),     [0x0082d830] = FlagGetter(0x100),      // fadewhentargeted
        [0x0082cf70] = FlagSetter(0x20),      [0x0082d010] = FlagGetter(0x20),       // font3duseglowcolor
    };

    HudFieldFn HudFieldCallback(uint address, string field) =>
        s_hudFieldFns.TryGetValue(address, out HudFieldFn? fn) ? fn
            : throw Trap(address, $"hudelem field '{field}' callback is not ported");

    // ===== t6mp 0082dce0: HudElem_SetFontScale(he, index) (server 00596cf0) =====
    // Scr_GetFloat(0) (x87; fst dword), fcompi against 0: not "0 < v" (a NaN passes) is Scr_Error(0, "font scale was %g;
    // should be > 0"); a scale above 4.2 (comisd of the float against the double 4.2) is stored as the float 4.2f.
    void HudElem_SetFontScale(uint he)
    {
        double v = GscVm.Scr_GetFloat(inst, 0);
        float fs = (float)v;
        if (!(0.0 < v) && !double.IsNaN(v))
            GscVm.Scr_Error(inst, $"font scale was {GscCrt.FormatG(fs)}; should be > 0", false);
        Hm<float>(he, HE_fontScale) = (double)fs > 4.2 ? 4.199999809265137f : fs;
    }

    // ===== t6mp 0082d8a0 / 0082dac0: HudElem_SetColor / HudElem_SetGlowColor =====
    void HudElem_SetColorBytes(uint he, int offset)
    {
        Span<float> v = stackalloc float[3];
        GscVm.Scr_GetVector(inst, 0, v);
        Hm<byte>(he, offset) = HudColorByte(v[0]);
        Hm<byte>(he, offset + 1) = HudColorByte(v[1]);
        Hm<byte>(he, offset + 2) = HudColorByte(v[2]);
    }

    // ===== t6mp 0082d9b0 / 0082dbd0: HudElem_GetColor / HudElem_GetGlowColor =====
    // (byte * 1/255 [00bd2b2c: 3b808081]) in float for r, g, b; Scr_AddVector.
    void HudElem_GetColorBytes(uint he, int offset)
    {
        const float scale = 0.003921568859368563f;
        GscVm.Scr_AddVector(inst, [Hm<byte>(he, offset) * scale, Hm<byte>(he, offset + 1) * scale, Hm<byte>(he, offset + 2) * scale]);
    }

    // ===== t6mp 0082cd50: HudElem_SetFontStyle3d(he, index) (server 00595d70) =====
    // "normal": bits 8 and 0x10 cleared; "shadowed": 8 set, 0x10 cleared; "shadowedmore": 0x10 set, 8 cleared; anything
    // else the parameter error "unknown text style '%s', should be normal, shadowed, or shadowedmore" (Scr_ParamError 0).
    void HudElem_SetFontStyle3d(uint he, int index)
    {
        string s = ParamString(0);
        if (string.Equals(s, "normal", StringComparison.OrdinalIgnoreCase))
        {
            HudFieldWrite(he, index, HudFieldRead(he, index) & ~0x8);
            HudFieldWrite(he, index, HudFieldRead(he, index) & ~0x10);
        }
        else if (string.Equals(s, "shadowed", StringComparison.OrdinalIgnoreCase))
        {
            HudFieldWrite(he, index, HudFieldRead(he, index) | 0x8);
            HudFieldWrite(he, index, HudFieldRead(he, index) & ~0x10);
        }
        else if (string.Equals(s, "shadowedmore", StringComparison.OrdinalIgnoreCase))
        {
            HudFieldWrite(he, index, HudFieldRead(he, index) | 0x10);
            HudFieldWrite(he, index, HudFieldRead(he, index) & ~0x8);
        }
        else
            GscVm.Scr_ParamError(inst, 0, $"unknown text style '{s}', should be normal, shadowed, or shadowedmore");
    }

    // ===== t6mp 0082cf20: HudElem_GetFontStyle3d (server 00595f60) =====
    void HudElem_GetFontStyle3d(uint he)
    {
        uint flags = Hm<uint>(he, HE_flags);
        GscVm.Scr_AddString(inst, Z((flags & 8) != 0 ? g_he_textstyle[1] : (flags & 0x10) != 0 ? g_he_textstyle[2] : g_he_textstyle[0]));
    }

    // ===== t6mp 006644a0: Scr_GetHudElemField(entnum, offset) (server 00597090) =====
    // G2: Scr_GetObjectField case 1 calls this.
    public void Hud_GetObjectField(int entnum, int offset)
    {
        uint he = HudElem(entnum);
        uint getter = HudFieldWord(offset, HF_getter);
        if (getter != 0)
        {
            HudFieldCallback(getter, GameFields.HudElemFields[offset].Name)(this, he, offset);
            return;
        }
        int ofs = (int)HudFieldWord(offset, HF_ofs);
        switch (HudFieldWord(offset, HF_size))
        {
            case 1:
                GScr_GetGenericField(he, fieldtype_t.F_BYTE, ofs, 0);
                return;
            case 2:
                GScr_GetGenericField(he, fieldtype_t.F_SHORT, ofs, 0);
                return;
            default:
                GScr_GetGenericField(he, (fieldtype_t)HudFieldWord(offset, HF_type), ofs, 0);
                return;
        }
    }

    // ===== t6mp 00554360: the hud elem field setter dispatch (server 005f3b60 case 1) =====
    // The entry's setter, else GScr_SetGenericField (007059d0) of its type. Always true (the field exists).
    // G2: Scr_SetObjectField case 1 returns this.
    public bool Hud_SetObjectField(int entnum, int offset)
    {
        uint he = HudElem(entnum);
        uint setter = HudFieldWord(offset, HF_setter);
        if (setter != 0)
            HudFieldCallback(setter, GameFields.HudElemFields[offset].Name)(this, he, offset);
        else
            GScr_SetGenericField(he, (fieldtype_t)HudFieldWord(offset, HF_type), (int)HudFieldWord(offset, HF_ofs), 0);
        return true;
    }
}
