using T6.Content.Hks;
using static T6.Content.Hks.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// cl_keys: the key-binding state and its commands as t6mp runs them, transcribed from the decrypted image (addresses
// in every banner; the tables are LuiCodKeys.Table.g.cs). The binding state is playerKeys[0].keys[256].binding[2]
// (LuiCodEngine.keyBindings, 011bf04c); a binding is an index into the binding command table (00d492a0; 0 = none).
// Com_Init's startup configs (default_mp.cfg, default_mp_controls[_<language>].cfg, the players' bindings_mp.bdg,
// updateMustHaveBindings) fill it through bind / unbind / bindaxis (LuiCodHost.ExecStartupConfigs).
// ============================================================================

/// <summary>The engine key-binding services over <see cref="LuiCodEngine.keyBindings"/> (the default
/// <see cref="LuiCodEngine.KeyBindings"/>).</summary>
internal sealed class LuiCodKeyBindingState : ILuiCodKeyBindings
{
    public int GetBindingForCmd(ReadOnlySpan<byte> command) => LuiCodKeys.Key_GetBindingForCmd(command);

    public int GetCommandAssignment(int localClientNum, int binding, Span<int> twoKeys, int bindIndex, bool gamePadOnly) =>
        LuiCodKeys.Key_GetCommandAssignmentInternal(localClientNum, binding, twoKeys, bindIndex, gamePadOnly);

    public byte[] KeynumToString(int keynum) => LuiCodKeys.Key_KeynumToString(keynum, true);
}

internal sealed partial class LuiCodEngine
{
    /// <summary>gpad axis map (t6mp 011bed90): per virtual axis {real axis, mapping type}; -1 when unbound
    /// (unbindallaxis).</summary>
    public readonly int[] gpadVirtualAxisReal = [0, 0, 0, 0, 0, 0];
    public readonly int[] gpadVirtualAxisMap = [0, 0, 0, 0, 0, 0];

    /// <summary>The console's channel-filter changed flag (t6mp 02a1ac14 bit 0, con_showchannel / con_hidechannel).</summary>
    public int conChannelFilterFlags;
}

internal static partial class LuiCodKeys
{
    static LuiCodEngine E => LuiCodEngine.Current;

    // The gamepad keynums (Key_IsGamepadKey, the 00414920 test): 1..6, 0x0e..0x19, 0x1c..0x1f.
    static bool IsGamepadKey(int key)
    {
        byte k = (byte)key;
        return (k >= 1 && k <= 6) || (k >= 0x0e && k <= 0x19) || (byte)(k - 0x1c) <= 3;
    }

    static bool IStrEq(ReadOnlySpan<byte> a, string b)
    {
        if (a.Length != b.Length)
            return false;
        for (int i = 0; i < a.Length; ++i)
        {
            int x = a[i], y = b[i];
            if (x >= 'A' && x <= 'Z')
                x += 0x20;
            if (y >= 'A' && y <= 'Z')
                y += 0x20;
            if (x != y)
                return false;
        }
        return true;
    }

    // t6mp 006e8110: Key_GetBindingForCmd(command): the index of the command in the binding table (I_stricmp), 0 when
    // none (index 0 is "").
    public static int Key_GetBindingForCmd(ReadOnlySpan<byte> command)
    {
        for (int i = 0; i < s_bindingCommands.Length; ++i)
        {
            if (IStrEq(command, s_bindingCommands[i]))
                return i;
        }
        return 0;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007eaa10: Key_GetCommandAssignmentInternal(lcn, binding, twoKeys, bindIndex, gamePadOnly): binding 0 -> 0.
    // twoKeys = {-1, -1}; over keys 0..255: gamePadOnly skips non-gamepad keys; with the gamepad the last input
    // (00423bd0: Com_LocalClient_LastInput_Get == LAST_INPUT_GAMEPAD) only gamepad keys count, else only the others;
    // a key whose binding[bindIndex] is the binding is recorded; stops at two. Returns the count.
    // ---------------------------------------------------------------------------------------------------------------
    public static int Key_GetCommandAssignmentInternal(int localClientNum, int binding, Span<int> twoKeys, int bindIndex, bool gamePadOnly)
    {
        if (binding == 0)
            return 0;
        twoKeys[0] = twoKeys[1] = -1;
        int count = 0;
        var e = E;
        for (int key = 0; key < 0x100; ++key)
        {
            bool gamepadKey = IsGamepadKey(key);
            if (gamePadOnly && !gamepadKey)
                continue;
            bool usingGamepad = LuiCodSeam.Com_LocalClient_LastInput_Get(localClientNum) == 0;
            if (usingGamepad != gamepadKey)
                continue;
            if (e.keyBindings[key, bindIndex] == binding)
            {
                twoKeys[count++] = key;
                if (count == 2)
                    break;
            }
        }
        return count;
    }

    // t6mp 007eaae0 (desc; twoKeys in ESI, binding in EDI, lcn in EDX, bindIndex on the stack): the keyboard keys (no
    // gamepad key) bound to a binding in slot bindIndex, twoKeys = {-1, -1} first, at most two. Binding 0 -> 0.
    static int Key_GetKeyboardAssignment(int localClientNum, int binding, Span<int> twoKeys, int bindIndex)
    {
        if (binding == 0)
            return 0;
        twoKeys[0] = twoKeys[1] = -1;
        int count = 0;
        var e = E;
        for (int key = 0; key < 0x100; ++key)
        {
            if (IsGamepadKey(key))
                continue;
            if (e.keyBindings[key, bindIndex] == binding)
            {
                twoKeys[count++] = key;
                if (count == 2)
                    break;
            }
        }
        return count;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0064ceb0: Key_KeynumToString(lcn, keynum, translate). -1: "<KEY NOT FOUND>"; above 0xff: "<OUT OF RANGE>".
    // 0x21..0x7e except '"': the character upper-cased (a one-byte buffer, 011c2b48), except ';' untranslated (its
    // table name). Translating: a gamepad key's font icon (00d494c0), a mouse key 0xc8..0xce's (00d49540), else the
    // localization key (011c2748). Untranslated: the key name (011c0048). No name: "0x" and two lower-case hex digits.
    // ---------------------------------------------------------------------------------------------------------------
    public static byte[] Key_KeynumToString(int keynum, bool translate)
    {
        if (keynum == -1)
            return "<KEY NOT FOUND>"u8.ToArray();
        if ((uint)keynum > 0xff)
            return "<OUT OF RANGE>"u8.ToArray();
        if ((uint)(keynum - 0x21) <= 0x5d && keynum != 0x22)
        {
            if (keynum != 0x3b || translate)
                return [(byte)(keynum >= 'a' && keynum <= 'z' ? keynum - 0x20 : keynum)];
            return Name(s_keyNames[keynum], keynum);
        }
        if (!translate)
            return Name(s_keyNames[keynum], keynum);
        if (IsGamepadKey(keynum))
        {
            foreach (var (k, name) in s_gamepadKeyIcons)
            {
                if (k == keynum)
                    return System.Text.Encoding.Latin1.GetBytes(name);
            }
        }
        else if ((uint)(keynum - 0xc8) <= 6)
        {
            foreach (var (k, name) in s_mouseKeyIcons)
            {
                if (k == keynum)
                    return System.Text.Encoding.Latin1.GetBytes(name);
            }
        }
        return Name(s_keyLocNames[keynum], keynum);
    }

    static byte[] Name(string? name, int keynum)
    {
        if (name != null)
            return System.Text.Encoding.Latin1.GetBytes(name);
        static byte Hex(int d) => (byte)(d > 9 ? d + 0x57 : d + 0x30);
        return [(byte)'0', (byte)'x', Hex(keynum >> 4), Hex(keynum & 0xf)];
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004b7510: Key_StringToKeynum(lcn, str): NULL or "" -> -1; one character -> that (signed) character;
    // "0x" + two hex digits (length 4; digits 0-9 or a-f, anything else 0) -> the byte; else the key-name table
    // (I_stricmp), -1 when none.
    // ---------------------------------------------------------------------------------------------------------------
    public static int Key_StringToKeynum(ReadOnlySpan<byte> str)
    {
        if (str.IsEmpty)
            return -1;
        if (str.Length == 1)
            return (sbyte)str[0];
        if (str[0] == '0' && str[1] == 'x' && str.Length == 4)
        {
            static int Digit(byte c) => c >= '0' && c <= '9' ? c - 0x30 : (uint)(c - 'a') <= 5 ? c - 0x57 : 0;
            return (Digit(str[2]) << 4) + Digit(str[3]);
        }
        for (int i = 0; i < 0x100; ++i)
        {
            if (s_keyNames[i] != null && IStrEq(str, s_keyNames[i]!))
                return i;
        }
        return -1;
    }

    // t6mp 004bba30: Key_SetBinding(lcn, keynum, binding, bindIndex): keynum -1 does nothing; else the slot is set and
    // the bindings-modified byte raised.
    static void Key_SetBinding(int keynum, int binding, int bindIndex)
    {
        if (keynum == -1)
            return;
        var e = E;
        e.bindingsModified = true;
        e.keyBindings[keynum, bindIndex] = binding;
    }

    // tolower (00a73d5d, the "C" locale) on a keynum.
    static int ToLower(int c) => c >= 'A' && c <= 'Z' ? c + 0x20 : c;

    // =============================================================================================================
    // Commands (CL_InitKeyCommands 0057e490 registers them)
    // =============================================================================================================

    // t6mp 005e6410: Key_Bind_f ("bind"): fewer than two arguments, or an unknown key: nothing. keynum = tolower(key);
    // with a third argument, its binding (Key_GetBindingForCmd; 0 does nothing) into slot 0.
    public static void Key_Bind_f(LuiCodCmd cmd)
    {
        int argc = cmd.Cmd_Argc();
        if (argc < 2)
            return;
        int keynum = Key_StringToKeynum(cmd.Cmd_Argv(1));
        if (keynum == -1)
            return;
        keynum = ToLower(keynum);
        if (argc == 2)
            return;
        int binding = Key_GetBindingForCmd(cmd.Cmd_Argv(2));
        if (binding != 0)
            Key_SetBinding(keynum, binding, 0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00605650: Key_Bind2_f ("bind2"): as bind, but the command is arguments 2.. joined with " " into a 0x400
    // buffer (I_strncat), an argument containing a space quoted with '"' when there are more than three arguments;
    // its binding (non-zero, key not -1) into slot 1.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Key_Bind2_f(LuiCodCmd cmd)
    {
        int argc = cmd.Cmd_Argc();
        if (argc < 2)
            return;
        int keynum = Key_StringToKeynum(cmd.Cmd_Argv(1));
        if (keynum == -1)
            return;
        keynum = ToLower(keynum);
        if (argc == 2)
            return;
        var buffer = new List<byte>();
        void Cat(ReadOnlySpan<byte> s)
        {
            foreach (byte b in s)
            {
                if (buffer.Count + 1 >= 0x400)
                    break;
                buffer.Add(b);
            }
        }
        for (int i = 2; i < argc; ++i)
        {
            bool quote = argc > 3 && cmd.Cmd_Argv(i).IndexOf((byte)' ') >= 0;
            if (quote)
                Cat("\""u8);
            Cat(cmd.Cmd_Argv(i));
            if (quote)
                Cat("\""u8);
            if (i != argc - 1)
                Cat(" "u8);
        }
        int binding = Key_GetBindingForCmd(buffer.ToArray());
        if (binding != 0 && keynum != -1)
        {
            E.keyBindings[keynum, 1] = binding;
            E.bindingsModified = true;
        }
    }

    // t6mp 005eb3a0 / 00589380: Key_Unbind_f / Key_Unbind2_f ("unbind" / "unbind2"): exactly two arguments; a known
    // key's slot 0 / 1 cleared (no tolower) and the modified byte raised.
    public static void Key_Unbind_f(LuiCodCmd cmd, int bindIndex)
    {
        if (cmd.Cmd_Argc() != 2)
            return;
        int keynum = Key_StringToKeynum(cmd.Cmd_Argv(1));
        if (keynum == -1)
            return;
        E.keyBindings[keynum, bindIndex] = 0;
        E.bindingsModified = true;
    }

    // t6mp 004c8790: Key_Unbindall_f ("unbindall"): both slots of every key cleared. t6mp 00662c10:
    // Key_Unbindall2_f ("unbindall2"): slot 1 of every key cleared. Each raises the modified byte.
    public static void Key_Unbindall_f(bool bothSlots)
    {
        var e = E;
        for (int key = 0; key < 0x100; ++key)
        {
            if (bothSlots)
                e.keyBindings[key, 0] = 0;
            e.keyBindings[key, 1] = 0;
            e.bindingsModified = true;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 004ddf70 (updateMustHaveBindings, 005e8c10 -> lcn 0): every binding of the must-have list (00c6ec58) with
    // no keyboard key in slot 0 gets the first free digit / lower-case letter key (00629ff0: the first '0'..'9' /
    // 'a'..'z' key whose slot 0 is empty). The keyboard keys of binding 0x3f lose their slot-1 binding; the keyboard
    // keys of binding 0x2d get 0x3f in slot 1.
    // ---------------------------------------------------------------------------------------------------------------
    public static void Key_UpdateMustHaveBindings(int localClientNum)
    {
        var e = E;
        Span<int> twoKeys = stackalloc int[2];
        foreach (int binding in s_mustHaveBindings)
        {
            if (Key_GetKeyboardAssignment(localClientNum, binding, twoKeys, 0) != 0)
                continue;
            int key = -1;
            for (int k = 0; k < 0x100; ++k)
            {
                if (((k >= '0' && k <= '9') || (uint)(k - 'a') <= 0x19) && e.keyBindings[k, 0] == 0)
                {
                    key = k;
                    break;
                }
            }
            if (((key >= '0' && key <= '9') || (uint)(key - 'a') <= 0x19) && key != -1)
            {
                e.keyBindings[key, 0] = binding;
                e.bindingsModified = true;
            }
        }
        if (Key_GetKeyboardAssignment(localClientNum, 0x3f, twoKeys, 1) != 0)
        {
            if (twoKeys[0] != -1)
            {
                e.keyBindings[twoKeys[0], 1] = 0;
                e.bindingsModified = true;
            }
            if (twoKeys[1] != -1)
            {
                e.keyBindings[twoKeys[1], 1] = 0;
                e.bindingsModified = true;
            }
        }
        Key_GetKeyboardAssignment(localClientNum, 0x2d, twoKeys, 0);
        if (twoKeys[0] != -1)
        {
            e.keyBindings[twoKeys[0], 1] = 0x3f;
            e.bindingsModified = true;
        }
        if (twoKeys[1] != -1)
        {
            e.keyBindings[twoKeys[1], 1] = 0x3f;
            e.bindingsModified = true;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 007ea280: CL_BindAxis_f ("bindaxis <real> [<virtual> [<map>]]"): each name is upper-cased (00492990) and
    // looked up (I_stricmp) in its table; an unknown real axis does nothing; an unknown virtual axis or mapping does
    // nothing; the mapping defaults to 1 (MAP_LINEAR) without a fourth argument. gpad map[virtual] = {real, mapping},
    // the bindings-modified byte raised. With only the real axis, retail writes one entry BEFORE the table (index
    // -1): a loud trap.
    // ---------------------------------------------------------------------------------------------------------------
    public static void CL_BindAxis_f(LuiCodCmd cmd)
    {
        int argc = cmd.Cmd_Argc();
        if (argc < 2)
            return;
        static int Find(ReadOnlySpan<byte> arg, string[] names)
        {
            for (int i = 0; i < names.Length; ++i)
            {
                if (IStrEq(arg, names[i]))
                    return i;
            }
            return -1;
        }
        int real = Find(Truncate(cmd.Cmd_Argv(1)), s_realAxisNames);
        if (real == -1)
            return;
        if (argc <= 2)
            throw new HksTrapException(0x007ea418, "bindaxis with no virtual axis writes gpad map[-1] in retail");
        int virt = Find(Truncate(cmd.Cmd_Argv(2)), s_virtualAxisNames);
        if (virt == -1)
            return;
        int map = 1;
        if (argc > 3)
        {
            map = Find(Truncate(cmd.Cmd_Argv(3)), s_axisMapNames);
            if (map == -1)
                return;
        }
        var e = E;
        e.gpadVirtualAxisReal[virt] = real;
        e.gpadVirtualAxisMap[virt] = map;
        e.bindingsModified = true;
    }

    // The I_strncpyz(buf, arg, 0x400) copy the axis names are compared from (their I_strupr copy is compared
    // case-insensitively, so the case change is not observable).
    static ReadOnlySpan<byte> Truncate(ReadOnlySpan<byte> s) => s.Length > 0x3ff ? s[..0x3ff] : s;

    // t6mp 007ea440: CL_UnbindAllAxis_f ("unbindallaxis"): every virtual axis' real axis = -1 (the mappings stay).
    public static void CL_UnbindAllAxis_f()
    {
        var e = E;
        for (int i = 0; i < 6; ++i)
            e.gpadVirtualAxisReal[i] = -1;
    }
}

internal static partial class LuiCodFunctions
{
    // Paired PC callbacks MP 0097cef0 / ZM 00979a60. Arm the existing
    // HandleKeyBind path; slot selection uses numeric truncation, not Lua truth.
    // Retail indexes the controller globals directly without a range clamp.
    [LuiCodFunction(0x0097cef0)]
    public static int LUI_CoD_LuaCall_BindCommand(uint L)
    {
        int controller = lui_t0_tointeger(L, 1);
        LuiCStr command = lui_t0_tostring(L, 2);
        int slot = lui_t0_tointeger(L, 3) != 0 ? 1 : 0;
        M.W32(unchecked(LuiCod.T6_LUI_CoD_keyBindSlot_desc + (uint)controller * 4), (uint)slot);
        if (command.IsNull)
            throw new HksTrapException(0x006e8110, "BindCommand: a NULL command is read by retail's I_stricmp");
        int binding = LuiCodKeys.Key_GetBindingForCmd(command.Bytes);
        M.W32(unchecked(LuiCod.T6_LUI_CoD_keyBindCommand_desc + (uint)controller * 4), (uint)binding);
        LuiCod.Set_LUI_CoD_keyBindMode_desc(controller, 1);
        return 0;
    }
}
