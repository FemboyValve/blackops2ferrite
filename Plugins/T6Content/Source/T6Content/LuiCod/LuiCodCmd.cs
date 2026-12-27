using T6.Content.Hks;

namespace T6.Content.LuiCod;

// ============================================================================
// The client's command system as t6mp runs it for LUI (Engine.Exec -> Cbuf_AddText, Engine.ExecNow ->
// Cbuf_ExecuteBuffer, Com_Frame -> Cbuf_Execute): the command buffer, the tokenizer (CmdArgs, the per-thread
// Sys_GetValue(4) block), the command list (cmd_functions 02538b54, most recently used first), the dvar fallback
// (Dvar_Command) and the missing-command report. Transcribed from the decrypted t6mp image (addresses in every
// banner); the dedicated server's com_cmds bodies (reference Engine/Modules source_part31.cpp) have the same shape.
//
// Commands: every name retail registers is in the list (LuiCodCmd.Table.g.cs, dumped from the image). A command
// whose body is transcribed (LuiCodCmd.Client.cs) runs it; any other registered name is a loud trap naming the t6mp
// function, never a silent "Unknown command". (Retail registers some of them later, e.g. with the cgame; on the
// front end such a name would be unknown there. The trap reports it instead of guessing.)
//
// Threads: the port runs the client on one thread, so Sys_EnterCriticalSection(0x33) / Sys_LeaveCriticalSection
// around the buffer have nothing to exclude and are not modelled.
// ============================================================================

/// <summary>A console command body: reads its arguments through the <see cref="LuiCodCmd"/> it runs on.</summary>
internal delegate void LuiCodCommandFunction(LuiCodCmd cmd);

internal sealed partial class LuiCodEngine
{
    /// <summary>The client's command system (buffer, tokenizer, command list).</summary>
    public readonly LuiCodCmd Cmd = new();
}

internal sealed partial class LuiCodCmd
{
    // ---- CmdArgs (ghidra_types.h CmdArgs; t6mp offsets in the comments) ---------------------------------------------

    /// <summary>One tokenizer state: the client's (Sys_GetValue(4)) or the server's (sv_cmd_args, t6mp 0255dd48); the
    /// tokenizer functions take it in a register (ESI / ECX / EAX).</summary>
    internal sealed partial class CmdArgs
    {
        internal int nesting = -1;                                   // +0
        internal readonly int[] localClientNum = new int[8];         // +0x04
        internal readonly int[] controllerIndex = new int[8];        // +0x24
        internal readonly uint[] itemDef = new uint[8];              // +0x44
        internal readonly int[] argshift = new int[8];               // +0x64
        internal readonly int[] argc = new int[8];                   // +0x84
        internal readonly int[] argv = new int[8];                   // +0xa4: the first argvPool slot of the level
        internal readonly byte[] textPool = new byte[8192];          // +0xc4
        internal readonly int[] argvPool = new int[512];             // +0x20c4: textPool offsets; -1 = NULL
        internal readonly int[] usedTextPool = new int[8];           // +0x28c4
        internal int totalUsedArgvPool;                              // +0x28e4
        internal int totalUsedTextPool;                              // +0x28e8

        /// <summary>Cmd_Argc: argc[nesting].</summary>
        public int Cmd_Argc() => argc[nesting];

        /// <summary>Cmd_Argv (inlined everywhere): argv[nesting][i] while i &lt; argc, else "" (00c18f98).</summary>
        public ReadOnlySpan<byte> Cmd_Argv(int i)
        {
            if (i >= argc[nesting])
                return ""u8;
            int p = argvPool[argv[nesting] + i];
            if (p < 0)
                return ""u8;
            int e = p;
            while (textPool[e] != 0)
                ++e;
            return textPool.AsSpan(p, e - p);
        }
    }

    /// <summary>The client's tokenizer state (Sys_GetValue(4)).</summary>
    readonly CmdArgs cmd_args = new();

    /// <summary>sv_cmd_args (t6mp 0255dd48): the server command tokenizer (Cmd_ExecuteServerString 006d7600).</summary>
    readonly CmdArgs sv_cmd_args = new();

    // ---- cmd_text[LOCAL_CLIENT_0] (02560634: data 0254dd48, maxsize 0x10000; Cbuf_Init 00637b50) and cmd_wait ----

    readonly byte[] cmdTextData = new byte[0x10000];
    const int cmdTextMaxSize = 0x10000;
    int cmdTextSize;
    internal void ClearPending()
    {
        if (cmd_args.nesting != -1 || sv_cmd_args.nesting != -1)
            throw new InvalidOperationException("Cannot clear command buffers while a command is executing");
        Array.Clear(cmdTextData);
        cmdTextSize = 0;
        cmd_wait = 0;
    }

    int cmd_wait;                                       // 0253dd30

    /// <summary>A registered command (cmd_function_s: next +0, name +4, function +0x10).</summary>
    sealed class CmdFunction(string name, uint address, LuiCodCommandFunction? function)
    {
        public readonly string Name = name;
        public readonly byte[] NameBytes = System.Text.Encoding.Latin1.GetBytes(name);
        public readonly uint Address = address;
        public LuiCodCommandFunction? Function = function;

        /// <summary>A retail name whose registration has not run (its function traps).</summary>
        public bool Placeholder;
    }

    /// <summary>cmd_functions (02538b54): most recently executed first (Cmd_ExecuteSingleCommandInternal moves a hit to
    /// the head).</summary>
    readonly List<CmdFunction> cmd_functions = [];

    /// <summary>Com_Printf (004ecfd0) channel for the missing-command report; the host's print.</summary>
    public Action<string>? Print;

    /// <summary>DIAGNOSTIC (the flow harness's --trap-report): an untranscribed console command is recorded in LuiCodCallReport and does nothing
    /// instead of ending the run.</summary>
    public static bool CensusContinueOnMissingCommand;

    public LuiCodCmd()
    {
        var bodies = LuiCodCmdClient.Bodies();
        foreach (var (name, functions) in s_retailCommands)
        {
            uint address = functions.Length == 1 ? functions[0] : 0;
            if (bodies.TryGetValue(name, out var body))
            {
                cmd_functions.Add(new CmdFunction(name, body.Address, body.Function));
                continue;
            }
            string where = functions.Length == 0 ? "a function the image stores from a register"
                : string.Join(" / ", functions.Select(f => f.ToString("x8")));
            cmd_functions.Add(new CmdFunction(name, address, _ =>
            {
                if (CensusContinueOnMissingCommand)
                {
                    LuiCodCallReport.Trap($"console command \"{name}\" ({where}, untranscribed)");
                    return;
                }
                throw new HksTrapException(address, $"console command \"{name}\" ({where}) is not transcribed yet");
            })
            { Placeholder = true });
        }
        foreach (var name in bodies.Keys)
        {
            if (!s_retailCommands.Any(c => c.Name == name))
                throw new InvalidOperationException($"LuiCodCmdClient body for \"{name}\": not a retail command");
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 006b4b20: Cmd_AddCommand(name, function, var): a command Cmd_FindCommand (0065a740, strcmp) finds is left as
    // it is (no message); else var {name, function} is linked at the list head. Every retail name is listed from
    // construction as a placeholder that traps until its registration runs: registering replaces the placeholder.
    // ---------------------------------------------------------------------------------------------------------------
    public void Cmd_AddCommand(string name, uint function, LuiCodCommandFunction body)
    {
        int i = cmd_functions.FindIndex(f => f.Name == name);
        if (i < 0)
            throw new InvalidOperationException($"Cmd_AddCommand(\"{name}\"): not a retail command");
        if (!cmd_functions[i].Placeholder)
            return;
        cmd_functions.RemoveAt(i);
        cmd_functions.Insert(0, new CmdFunction(name, function, body));
    }

    // =============================================================================================================
    // Arguments
    // =============================================================================================================

    /// <summary>Cmd_Argc: argc[nesting] of the client's tokenizer.</summary>
    public int Cmd_Argc() => cmd_args.Cmd_Argc();

    /// <summary>Cmd_Argv of the client's tokenizer.</summary>
    public ReadOnlySpan<byte> Cmd_Argv(int i) => cmd_args.Cmd_Argv(i);

    /// <summary>SV_Cmd_Argc: argc[nesting] of sv_cmd_args (the server commands read it).</summary>
    public int SV_Cmd_Argc() => sv_cmd_args.Cmd_Argc();

    /// <summary>SV_Cmd_Argv (inlined): argv[nesting][i] of sv_cmd_args.</summary>
    public ReadOnlySpan<byte> SV_Cmd_Argv(int i) => sv_cmd_args.Cmd_Argv(i);

    /// <summary>Cmd_LocalClientNum: localClientNum[nesting].</summary>
    public int Cmd_LocalClientNum() => cmd_args.localClientNum[cmd_args.nesting];

    /// <summary>Cmd_ControllerIndex: controllerIndex[nesting].</summary>
    public int Cmd_ControllerIndex() => cmd_args.controllerIndex[cmd_args.nesting];

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00403110: Cmd_ArgsBuffer(start, buffer, size 0x1000): buffer = ""; for each argument from `start`, the
    // running length += strlen + 1 stops the loop at 0xffe; I_strncat the argument and, unless it is the last, " "
    // (00c05708).
    // ---------------------------------------------------------------------------------------------------------------
    public byte[] Cmd_ArgsBuffer(int start, int size)
    {
        var buffer = new List<byte>();
        int count = Cmd_Argc();
        int total = 0;
        for (int i = start; i < count; ++i)
        {
            var arg = Cmd_Argv(i);
            total += arg.Length + 1;
            if (total >= 0xffe)
                break;
            I_strncat(buffer, size, arg);
            if (i != count - 1)
                I_strncat(buffer, size, " "u8);
        }
        return [.. buffer];
    }

    // t6mp 005bbeb0: I_strncat(dest, size, src): appends while the result (with its NUL) fits in size.
    static void I_strncat(List<byte> dest, int size, ReadOnlySpan<byte> src)
    {
        foreach (byte b in src)
        {
            if (dest.Count + 1 >= size)
                break;
            dest.Add(b);
        }
    }

    // =============================================================================================================
    // Tokenizer
    // =============================================================================================================

    // t6mp 00888560: Cmd_IsWhiteSpaceChar (AL): 0x14 / 0x15 / 0x16 and anything above 0x20 (unsigned) are not
    // white space; below that, the characters 00414920 treats as special (1..6, 0x0e..0x19, 0x1c..0x1f) are not.
    static bool Cmd_IsWhiteSpaceChar(byte c)
    {
        if (c == 0x14 || c == 0x15 || c == 0x16 || c > 0x20)
            return false;
        bool special = (c >= 1 && c <= 6) || (c >= 0x0e && c <= 0x19) || (byte)(c - 0x1c) <= 3;
        return !special;
    }

    static byte At(byte[] text, int i) => i < text.Length ? text[i] : (byte)0;

    internal sealed partial class CmdArgs
    {
        // t6mp 00888590: Cmd_EmitChar (letter in DL, args in ECX): textPool[total] = letter; total = min(total + 1, 0x1ffe).
        internal void Cmd_EmitChar(byte letter)
        {
            textPool[totalUsedTextPool] = letter;
            int n = totalUsedTextPool + 1;
            if (n >= 0x1ffe)
                n = 0x1ffe;
            totalUsedTextPool = n;
        }

        // t6mp 008885c0: Cmd_EmitString (str in EDX, args in EAX): the characters while total < 0x1fff, then a NUL
        // (total + 1, unclamped).
        internal void Cmd_EmitString(ReadOnlySpan<byte> str)
        {
            foreach (byte c in str)
            {
                if (c == 0 || (uint)totalUsedTextPool >= 0x1fff)
                    break;
                textPool[totalUsedTextPool] = c;
                ++totalUsedTextPool;
            }
            textPool[totalUsedTextPool] = 0;
            ++totalUsedTextPool;
        }

        // ---------------------------------------------------------------------------------------------------------------
        // t6mp 008886b0: Cmd_TokenizeStringInternal (text in EAX, args in ECX; max_tokens, evalExpressions, argv on the
        // stack). Skips white space, // (to the end) and /* */ comments; each token's start goes to argv. The last allowed
        // token takes the rest of the line verbatim (with its NUL). With evalExpressions, a token starting '(' is a menu
        // expression (Cmd_EvaluateExpression 00888610) and one starting '@' a localized reference (up to 0x30 characters,
        // SEH_StringEd_GetString of the name after '@', else the token itself, through Cmd_EmitString). A quoted token
        // runs to the closing quote (\" is a literal quote); any other token runs to white space or a comment start.
        // ---------------------------------------------------------------------------------------------------------------
        internal int Cmd_TokenizeStringInternal(byte[] text, int p, int max_tokens, bool evalExpressions, int argvSlot)
        {
            int count = 0;
            while (true)
            {
                if (At(text, p) == 0)
                    return count;
                if (Cmd_IsWhiteSpaceChar(At(text, p)))
                {
                    ++p;
                    continue;
                }
                if (At(text, p) == '/')
                {
                    byte next = At(text, p + 1);
                    if (next == '/')
                        return count;
                    if (next == '*')
                    {
                        p += 2;
                        while (true)
                        {
                            byte c = At(text, p);
                            if (c == 0)
                                return count;
                            if (c == '*' && At(text, p + 1) == '/')
                                break;
                            ++p;
                        }
                        if (At(text, p) == 0)
                            return count;
                        p += 2;
                        continue;
                    }
                }
                argvPool[argvSlot + count] = totalUsedTextPool;
                ++count;
                if (--max_tokens == 0)
                {
                    while (true)
                    {
                        byte c = At(text, p);
                        textPool[totalUsedTextPool] = c;
                        int n = totalUsedTextPool + 1;
                        if (n >= 0x1ffe)
                            n = 0x1ffe;
                        totalUsedTextPool = n;
                        if (c == 0)
                            return count;
                        ++p;
                    }
                }
                if (evalExpressions && At(text, p) == '(')
                {
                    // Cmd_EvaluateExpression (006621d0 / t6mp 00888610): the menu expression's value replaces it (LuiCodCmd.Expression.cs).
                    Cmd_EmitString(LuiCodCmdExpression.Evaluate(text, ref p, 0));
                    if (At(text, p) == 0)
                        return count;
                    continue;
                }
                if (evalExpressions && At(text, p) == '@')
                {
                    var name = new List<byte>();
                    while (name.Count < 0x30)
                    {
                        byte c = At(text, p);
                        if (c == 0 || Cmd_IsWhiteSpaceChar(c))
                            break;
                        name.Add(c);
                        ++p;
                    }
                    byte[] token = [.. name];
                    LuiCStr localized = LuiCodSeam.LUI_CoD_T0Seam_SEH_StringEdGetString(LuiCStr.Copy(token.AsSpan(1)));
                    Cmd_EmitString(localized.IsNull ? token : localized.Bytes);
                    if (At(text, p) == 0)
                        return count;
                    continue;
                }
                if (At(text, p) == '"')
                {
                    ++p;
                    while (true)
                    {
                        byte c = At(text, p);
                        if (c == 0 || c == '"')
                            break;
                        if (c == '\\' && At(text, p + 1) == '"')
                            ++p;
                        Cmd_EmitChar(At(text, p));
                        ++p;
                    }
                    Cmd_EmitChar(0);
                    if (At(text, p) == 0)
                        return count;
                    ++p;
                    if (At(text, p) == 0)
                        return count;
                    continue;
                }
                while (true)
                {
                    Cmd_EmitChar(At(text, p));
                    ++p;
                    byte c = At(text, p);
                    if (c == 0)
                    {
                        Cmd_EmitChar(0);
                        return count;
                    }
                    if (Cmd_IsWhiteSpaceChar(c) || (c == '/' && (At(text, p + 1) == '/' || At(text, p + 1) == '*')))
                    {
                        Cmd_EmitChar(0);
                        break;
                    }
                }
            }
        }

        // ---------------------------------------------------------------------------------------------------------------
        // t6mp 008888f0: Cmd_TokenizeStringKernel (args in ESI): a new nesting level with its local client, controller,
        // item and argv at the argv pool's end; argc from Cmd_TokenizeStringInternal; the pools advance by what it used.
        // ---------------------------------------------------------------------------------------------------------------
        internal void Cmd_TokenizeStringKernel(int lcn, int controller, uint item, byte[] text, int p, int max_tokens, bool evalExpressions)
        {
            ++nesting;
            usedTextPool[nesting] = -totalUsedTextPool;
            itemDef[nesting] = item;
            localClientNum[nesting] = lcn;
            controllerIndex[nesting] = controller;
            argv[nesting] = totalUsedArgvPool;
            argshift[nesting] = 0;
            argc[nesting] = Cmd_TokenizeStringInternal(text, p, max_tokens, evalExpressions, argv[nesting]);
            totalUsedArgvPool += argc[nesting];
            usedTextPool[nesting] += totalUsedTextPool;
        }

        // t6mp 00694a50: Cmd_EndTokenizedString: unless nesting is -1, give back the level's argv (argc + argshift) and
        // text, and drop the level.
        internal void Cmd_EndTokenizedString()
        {
            if (nesting == -1)
                return;
            totalUsedArgvPool -= argc[nesting];
            totalUsedArgvPool -= argshift[nesting];
            totalUsedTextPool -= usedTextPool[nesting];
            --nesting;
        }

        // t6mp 004e1640: Cmd_ShiftArgs(count, args): count = min(count, argc); argv[i] = argv[i + count] (NULL past argc);
        // argshift += count; argc -= count.
        internal void Cmd_ShiftArgs(int count)
        {
            int n = argc[nesting];
            if (n < count)
                count = n;
            for (int i = 0; i < argc[nesting]; ++i)
                argvPool[argv[nesting] + i] = i + count >= n ? -1 : argvPool[argv[nesting] + i + count];
            argshift[nesting] += count;
            argc[nesting] -= count;
        }
    }

    // The client tokenizer's entry points (the functions on cmd_args).
    void Cmd_TokenizeStringKernel(int lcn, int controller, uint item, byte[] text, int p, int max_tokens, bool evalExpressions) =>
        cmd_args.Cmd_TokenizeStringKernel(lcn, controller, item, text, p, max_tokens, evalExpressions);

    void Cmd_EndTokenizedString() => cmd_args.Cmd_EndTokenizedString();

    void Cmd_ShiftArgs(int count) => cmd_args.Cmd_ShiftArgs(count);

    // =============================================================================================================
    // Execution
    // =============================================================================================================

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 008889c0: Cmd_ExecuteSingleCommandInternal (lcn in EAX; controller, item, text, noMissingReport) - also
    // inlined in Cbuf_ExecuteBufferInternal (00888f70), which reports a missing command unconditionally (the flag is
    // false there). A leading "p0" / "P0" selects local client 0 (and its controller, 00534d70, when that changes it).
    // Tokenized with 0x200 - the used argv slots and expressions on; no tokens: done. "if <n> cmd" (00c44f14) with more
    // than two arguments: atoi(argv[1]) == 0 ends, else the two are shifted off. An argv[0] containing a space ends.
    // A registered command moves to the list head and runs: a NULL function falls to the dvar path, the shared no-op
    // 00909e90 (commands the server runs) waits for the server and executes the text there (Cmd_ExecuteServerString,
    // LuiCodCmd.Server.cs). Otherwise Dvar_Command; then, with sv_running set, the server's ConsoleCommand (trap); then, with
    // missingCommandWillError set and the flag clear, Com_Printf(1, "Unknown command \"%s\"\n"). Always ends the
    // tokenized string.
    // ---------------------------------------------------------------------------------------------------------------
    public void Cmd_ExecuteSingleCommandInternal(int lcn, int controller, uint item, byte[] text, bool noMissingReport)
    {
        int p = 0;
        if (text.Length > 0 && text[0] != 0)
        {
            byte c0 = text[0];
            if ((c0 == 'p' || c0 == 'P') && At(text, 1) >= '0' && At(text, 1) < '1')
            {
                int newLcn = At(text, 1) - '0';
                p = 2;
                if (newLcn != lcn)
                {
                    lcn = newLcn;
                    controller = LuiCodSeam.Com_LocalClient_GetControllerIndex(newLcn);
                }
            }
        }
        Cmd_TokenizeStringKernel(lcn, controller, item, text, p, 0x200 - cmd_args.totalUsedArgvPool, true);
        try
        {
            if (Cmd_Argc() == 0)
                return;
            if (I_stricmp(Cmd_Argv(0), "if"u8) == 0 && Cmd_Argc() > 2)
            {
                if (LuiCodSeam.atoi(LuiCStr.Copy(Cmd_Argv(1))) == 0)
                    return;
                Cmd_ShiftArgs(2);
            }
            byte[] name = Cmd_Argv(0).ToArray();
            if (Array.IndexOf(name, (byte)' ') >= 0)
                return;
            for (int i = 0; i < cmd_functions.Count; ++i)
            {
                var f = cmd_functions[i];
                if (I_stricmp(name, f.NameBytes) != 0)
                    continue;
                cmd_functions.RemoveAt(i);
                cmd_functions.Insert(0, f);
                if (f.Function == null)
                    break;
                if (f.Address == 0x00909e90)
                {
                    // 00888bb3..00888bc1: the text after the "p0" prefix (EBP) through the server's command list.
                    SV_WaitServer();
                    Cmd_ExecuteServerString(text[p..]);
                    return;
                }
                f.Function(this);
                return;
            }
            if (Dvar_Command())
                return;
            if (DvarBool("sv_running", 0x02562bc8))
                throw new HksTrapException(0x00473d10, "ConsoleCommand (a command for a running server) is not transcribed yet");
            if (DvarBool("missingCommandWillError", 0x025e45e8) && !noMissingReport)
                Print?.Invoke($"Unknown command \"{System.Text.Encoding.Latin1.GetString(name)}\"\n");
        }
        finally
        {
            Cmd_EndTokenizedString();
        }
    }

    // A boot dvar the command path reads through its registered pointer (the named global's t6mp address).
    static bool DvarBool(string name, uint global)
    {
        var dvar = Dvars.Current.Dvar_FindVar(name)
            ?? throw new HksTrapException(global, $"the command system reads dvar {name}, which the port does not register");
        return Dvars.Dvar_GetBool(dvar);
    }

    // t6mp 005b9a00: I_stricmp (I_strnicmp with 0x7fffffff): ASCII case-insensitive; 0 when equal.
    static int I_stricmp(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        for (int i = 0; ; ++i)
        {
            int ca = i < a.Length ? a[i] : 0, cb = i < b.Length ? b[i] : 0;
            if (ca != cb)
            {
                if (ca >= 'A' && ca <= 'Z')
                    ca += 0x20;
                if (cb >= 'A' && cb <= 'Z')
                    cb += 0x20;
                if (ca != cb)
                    return ca < cb ? -1 : 1;
            }
            if (ca == 0)
                return 0;
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0063df30: Dvar_Command: the dvar named argv[0] (Dvar_FindVar 0042d410), none: false. One argument: the
    // value is formatted and handed to 00909e90, the shared empty function (the print is compiled out), true. More:
    // Cmd_ArgsBuffer(1, 0x1000) and Dvar_SetCommand(argv[0], text) (00462310), true.
    // ---------------------------------------------------------------------------------------------------------------
    bool Dvar_Command()
    {
        var dvars = Dvars.Current;
        byte[] name = Cmd_Argv(0).ToArray();
        if (dvars.Dvar_FindVar(name) == null)
            return false;
        if (Cmd_Argc() == 1)
            return true;
        byte[] text = Cmd_ArgsBuffer(1, 0x1000);
        dvars.Dvar_SetCommand(name, text);
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00888f70: Cbuf_ExecuteBufferInternal (lcn, controller, item, text): line by line - a line ends at ';'
    // outside quotes, '\n' or '\r', at most 0xfff characters copied - each through the inlined
    // Cmd_ExecuteSingleCommandInternal. t6mp 004e78c0 Cbuf_ExecuteBuffer passes item NULL.
    // ---------------------------------------------------------------------------------------------------------------
    public void Cbuf_ExecuteBuffer(int lcn, int controller, ReadOnlySpan<byte> text) =>
        Cbuf_ExecuteBufferInternal(lcn, controller, 0, text);

    /// <summary>Cbuf_ExecuteBufferInternal with the menu item whose script runs the text (Script_ExecNow, server
    /// 006c0660): the tokenizer evaluates the line's expressions against it.</summary>
    public void Cbuf_ExecuteBufferInternal(int lcn, int controller, uint item, ReadOnlySpan<byte> text)
    {
        int end = text.IndexOf((byte)0);
        byte[] rest = (end >= 0 ? text[..end] : text).ToArray();
        int pos = 0, len = rest.Length;
        while (len != 0)
        {
            int quotes = 0, i = 0;
            for (; i < len; ++i)
            {
                byte c = rest[pos + i];
                if (c == '"')
                    ++quotes;
                if ((quotes & 1) == 0 && c == ';')
                    break;
                if (c == '\n' || c == '\r')
                    break;
            }
            if (i >= 0xfff)
                i = 0xfff;
            byte[] line = new byte[i + 1];
            Array.Copy(rest, pos, line, 0, i);
            if (i != len)
                ++i;
            pos += i;
            len -= i;
            Cmd_ExecuteSingleCommandInternal(lcn, controller, item, line, false);
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00888d10: Cmd_ExecBindings(lcn, controller, text): split into lines like Cbuf_ExecuteBufferInternal; each
    // line is tokenized (expressions on) and executed through Cmd_ExecuteSingleCommandInternal(lcn, controller, NULL,
    // line, false) only when its first token is bind, bind2, unbindAll, unbindallaxis or bindaxis (I_stricmp); the
    // line's own tokenization is ended either way.
    // ---------------------------------------------------------------------------------------------------------------
    public void Cmd_ExecBindings(int lcn, int controller, ReadOnlySpan<byte> text)
    {
        int end = text.IndexOf((byte)0);
        byte[] rest = (end >= 0 ? text[..end] : text).ToArray();
        int pos = 0, len = rest.Length;
        while (len != 0)
        {
            int quotes = 0, i = 0;
            for (; i < len; ++i)
            {
                byte c = rest[pos + i];
                if (c == '"')
                    ++quotes;
                if ((quotes & 1) == 0 && c == ';')
                    break;
                if (c == '\n' || c == '\r')
                    break;
            }
            if (i >= 0xfff)
                i = 0xfff;
            byte[] line = new byte[i + 1];
            Array.Copy(rest, pos, line, 0, i);
            if (i != len)
                ++i;
            pos += i;
            len -= i;
            Cmd_TokenizeStringKernel(lcn, controller, 0, line, 0, 0x200 - cmd_args.totalUsedArgvPool, true);
            try
            {
                if (Cmd_Argc() == 0)
                    continue;
                ReadOnlySpan<byte> first = Cmd_Argv(0);
                if (I_stricmp(first, "bind"u8) == 0 || I_stricmp(first, "bind2"u8) == 0 || I_stricmp(first, "unbindAll"u8) == 0 ||
                    I_stricmp(first, "unbindallaxis"u8) == 0 || I_stricmp(first, "bindaxis"u8) == 0)
                    Cmd_ExecuteSingleCommandInternal(lcn, controller, 0, line, false);
            }
            finally
            {
                Cmd_EndTokenizedString();
            }
        }
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 005bdf70: Cbuf_AddText(lcn, text): a leading "p0" / "P0" is skipped; when cmdsize + strlen reaches maxsize
    // nothing is added (no message); otherwise the text and its NUL are copied at cmdsize and cmdsize += strlen.
    // ---------------------------------------------------------------------------------------------------------------
    public void Cbuf_AddText(int lcn, ReadOnlySpan<byte> text)
    {
        _ = lcn;   // PC: one cmd_text
        int end = text.IndexOf((byte)0);
        if (end >= 0)
            text = text[..end];
        if (text.Length >= 2 && (text[0] == 'p' || text[0] == 'P') && text[1] >= '0' && text[1] < '1')
            text = text[2..];
        if (cmdTextSize + text.Length >= cmdTextMaxSize)
            return;
        text.CopyTo(cmdTextData.AsSpan(cmdTextSize));
        cmdTextData[cmdTextSize + text.Length] = 0;
        cmdTextSize += text.Length;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00889290: Cbuf_Execute(lcn, controller): while text is queued - a pending `wait` (cmd_wait) is counted down
    // and ends this frame's execution - the first line (as Cbuf_ExecuteBufferInternal splits it, at most 0xfff) is
    // removed from the buffer (memmove) and run through Cmd_ExecuteSingleCommandInternal(lcn, controller, NULL, line,
    // true): a missing command is not reported from the buffer.
    // ---------------------------------------------------------------------------------------------------------------
    public void Cbuf_Execute(int lcn, int controller)
    {
        while (cmdTextSize != 0)
        {
            if (cmd_wait != 0)
            {
                --cmd_wait;
                return;
            }
            int quotes = 0, i = 0;
            for (; i < cmdTextSize; ++i)
            {
                byte c = cmdTextData[i];
                if (c == '"')
                    ++quotes;
                if ((quotes & 1) == 0 && c == ';')
                    break;
                if (c == '\n' || c == '\r')
                    break;
            }
            if (i >= 0xfff)
                i = 0xfff;
            byte[] line = new byte[i + 1];
            Array.Copy(cmdTextData, line, i);
            if (i == cmdTextSize)
            {
                cmdTextSize = 0;
            }
            else
            {
                ++i;
                cmdTextSize -= i;
                Array.Copy(cmdTextData, i, cmdTextData, 0, cmdTextSize);
            }
            Cmd_ExecuteSingleCommandInternal(lcn, controller, 0, line, true);
        }
    }

    // t6mp 00421d40: Cmd_Wait_f: with exactly two arguments cmd_wait = atoi(argv[1]), else 1.
    internal void Cmd_Wait_f()
    {
        cmd_wait = Cmd_Argc() == 2 ? LuiCodSeam.atoi(LuiCStr.Copy(Cmd_Argv(1))) : 1;
    }
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The per-client "inside Cbuf_Execute" byte (t6mp 0253dd40 + lcn) Com_Frame's 0056d1b0 sets around
    /// Cbuf_Execute.</summary>
    public bool cmdInsideCbufExecute;
}
