using System.Text;
using T6.Content.Gsc;

namespace T6.Game;

// ============================================================================
// G4: Scr_ConstructMessageString (t6mp 00475cb0, server 005cd970) and its helpers -- the builtin parameters that become a
// hud / chat string: localized-string (istring) parameters separated by 0x14, plain strings and player names prefixed
// by 0x15. Used by settext, iprintln*, announcement, the client-dvar commands ...
// ============================================================================

internal sealed partial class T6ServerGame
{
    // ===== t6mp 00847ca0: Scr_ValidateLocalizedStringRef(parmIndex, string, len) (server 005eb010) =====
    // (edi = the string.) A reference longer than one character may hold only alpha-numerics and '_': else the
    // parameter error "Illegal localized string reference: %s must contain only alpha-numeric characters and
    // underscores".
    void Scr_ValidateLocalizedStringRef(uint parmIndex, string s, int len)
    {
        if (len <= 1)
            return;
        for (int i = 0; i < len; ++i)
        {
            char c = s[i];
            bool alnum = c < 0x80 && char.IsAsciiLetterOrDigit(c);
            if (!alnum && c != '_')
                GscVm.Scr_ParamError(inst, parmIndex,
                    $"Illegal localized string reference: {s} must contain only alpha-numeric characters and underscores");
        }
    }

    // ===== t6mp 00521e60: CS_DisplayName(clientState, mode) (server 00565a90) =====
    // mode 3: "[clan]name" (the clan tag at cs + 0xb0, the name at cs + 0x44); mode 1: the name; mode 2: "[clan]"; a
    // clan tag that is empty drops mode bit 2.
    string CS_DisplayName(uint cs, int mode)
    {
        uint name = cs + 0x44, clan = cs + 0xb0;
        if (mem.U8(clan) == 0)
            mode &= ~2;
        string Str(uint a)
        {
            var sb = new StringBuilder();
            for (; mem.U8(a) != 0; ++a)
                sb.Append((char)mem.U8(a));
            return sb.ToString();
        }
        return mode switch
        {
            3 => $"[{Str(clan)}]{Str(name)}",
            1 => Str(name),
            2 => $"[{Str(clan)}]",
            _ => "",
        };
    }

    // ===== t6mp 00475cb0: Scr_ConstructMessageString(first, last, errorContext, string, stringLimit) (server 005cd970) =====
    // Parameters first..last in order. An istring (type 3): Scr_GetIString, the reference validated, and 0x14 between
    // it and the text before it. An entity that is a client (pointer type 0x14): its display name (mode 3) + "^7".
    // Anything else: Scr_GetString -- the escape characters 0x14..0x16 are the parameter error "bad escape character
    // (%i) present in string", a letter in a non-localized string is Com_Error(7) when both loc_warnings and
    // loc_warningsAsErrors are set (nothing printed with only loc_warnings). Plain strings and names are prefixed by
    // 0x15 (when non-empty); 0x14..0x16 inside copied text become '.'. The text is limited to stringLimit - 1 bytes:
    // "%s is too long. Max length is %i\n" (parameter error). Returns the string (Latin-1, no NUL).
    public string Scr_ConstructMessageString(int first, int last, string errorContext, uint stringLimit)
    {
        bool locWarnings = DvarBool("loc_warnings");
        bool locWarningsAsErrors = DvarBool("loc_warningsAsErrors");
        var result = new List<byte>();
        for (int index = first; index <= last; ++index)
        {
            uint parm = (uint)index;
            byte[] text;
            bool prefix15;
            int type = GscVm.Scr_GetType(inst, parm);
            if (type == 3)
            {
                text = GscVm.Scr_GetIString(inst, parm).ToArray();
                Scr_ValidateLocalizedStringRef(parm, S(text), text.Length);
                prefix15 = false;
            }
            else if (type == 1 && GscVm.Scr_GetPointerType(inst, parm) == 0x14)
            {
                uint ent = Scr_GetEntity(parm);
                uint client = mem.U32(ent + GE.client);
                if (client == 0)
                    GscVm.Scr_ParamError(inst, parm, "Entity is not a player");
                text = B(CS_DisplayName(client + 0x54f0, 3) + "^7");
                prefix15 = true;
            }
            else
            {
                text = GscVm.Scr_GetString(inst, parm).ToArray();
                for (int i = 0; i < text.Length; ++i)
                {
                    sbyte c = (sbyte)text[i];
                    if (c is 0x14 or 0x15 or 0x16)
                        GscVm.Scr_ParamError(inst, parm, $"bad escape character ({(int)c}) present in string");
                    if (text[i] < 0x80 && char.IsAsciiLetter((char)text[i]))
                    {
                        if (locWarnings && locWarningsAsErrors)
                            throw Com_Error(7, $"non-localized {errorContext} strings are not allowed to have letters in them: \"{S(text)}\"");
                        break;
                    }
                }
                prefix15 = true;
            }
            if ((uint)(result.Count + text.Length + 1) >= stringLimit)
                GscVm.Scr_ParamError(inst, parm, $"{errorContext} is too long. Max length is {stringLimit}\n");
            if (prefix15)
            {
                if (text.Length != 0)
                    result.Add(0x15);
            }
            else if (result.Count != 0)
                result.Add(0x14);
            foreach (byte b in text)
                result.Add(b is 0x14 or 0x15 or 0x16 ? (byte)0x2e : b);
        }
        return S(result.ToArray());
    }
}
