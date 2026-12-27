using T6.Content.Hks;
using static T6.Content.LuiCod.BgParse;

namespace T6.Content.LuiCod;

// ============================================================================
// The console commands that end the process or hand over to another game executable (quit, startSingleplayer),
// transcribed from the decrypted t6mp image. What they do to the machine (the engine subsystems' shutdown, the Win32
// calls GetModuleFileNameA / ShellExecuteA / ExitProcess) goes through ILuiCodHostActions, which the host that owns
// the process implements (the Ferrite driver maps quit to its engine quit). With no host actions attached these
// commands are loud traps, never silent no-ops.
// ============================================================================

/// <summary>The process-level actions retail performs itself (the Win32 calls and the engine shutdown the host
/// owns).</summary>
internal interface ILuiCodHostActions
{
    /// <summary>GetModuleFileNameA(NULL, buffer, 0x104) (t6mp 0054ac9c): the running executable's path.</summary>
    byte[] GetModuleFileName();

    /// <summary>Com_Quit_f from 0068dc82 up to Sys_Quit's platform teardown (006f0c80..006f0cde: the client /
    /// server / renderer / sound / network shutdowns, timeEndPeriod, DeleteFileA of the lock file): the shutdown of
    /// the engine the host runs.</summary>
    void Shutdown();

    /// <summary>ShellExecuteA(NULL, "open", url, NULL, NULL, SW_SHOWNORMAL) (t6mp 00502bfa, on the thread
    /// Sys_StartProcess 0064c8a0 creates and waits for).</summary>
    void ShellExecuteOpen(byte[] url);

    /// <summary>ExitProcess(code) (t6mp 006f0cfb / 00502c02 / 0064c91a).</summary>
    void ExitProcess(int code);
}

internal sealed partial class LuiCodEngine
{
    /// <summary>The host's process actions (quit, launch another executable); null = the commands trap.</summary>
    public ILuiCodHostActions? HostActions;

    /// <summary>sys_exitCmdLine (t6mp 02b6a988, 0x400): the executable Sys_Quit starts before exiting.</summary>
    public readonly byte[] sys_exitCmdLine = new byte[0x400];

    /// <summary>The byte startSingleplayer clears and the zombies launcher (0061f6ea) sets (t6mp 02b6dcb8; the
    /// decrypted image holds no reader of it).</summary>
    public bool startProcessFlag_02b6dcb8;

    /// <summary>The executable name Sys_GetExeNameForGame_desc builds (t6mp 02b6de28, 0x100).</summary>
    public readonly byte[] s_exeNameForGame = new byte[0x100];
}

internal static class LuiCodHostActionCommands
{
    static LuiCodEngine E => LuiCodEngine.Current;

    static ILuiCodHostActions Host(uint address, string what) =>
        E.HostActions ?? throw new HksTrapException(address, $"{what}: no host process actions are attached (LuiCodEngine.HostActions)");

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0068dc40: Com_Quit_f ("quit"). With sv_running (02562bc8; Dvar_GetBool 00478710) and the party host flags
    // (0040ca80: 02562ac4 & 4 and not & 8) the server's host migration is started instead ("hostmigration_start" when
    // 006298e0 says none is running; com_quitRequested 025e3cec = 1): no server runs in the port, a loud trap. Else
    // the engine shutdown (0068dc82..; the host's) and Sys_Quit (006f0c80): the platform teardown (the host's), then a
    // pending sys_exitCmdLine is started (Sys_StartProcess 0064c8a0) and ExitProcess(0).
    // ---------------------------------------------------------------------------------------------------------------
    public static void Com_Quit_f(LuiCodCmd cmd)
    {
        _ = cmd;
        var svRunning = Dvars.Current.Dvar_FindVar("sv_running"u8)
            ?? throw new HksTrapException(0x0068dc40, "Com_Quit_f reads dvar sv_running (02562bc8), which the port does not register");
        if (Dvars.Dvar_GetBool(svRunning))
            throw new HksTrapException(0x0068dc52, "Com_Quit_f with sv_running: the server's host-migration path (0040ca80 / hostmigration_start) is not transcribed");
        var host = Host(0x0068dc82, "Com_Quit_f");
        host.Shutdown();
        Sys_Quit(host);
    }

    // t6mp 006f0c80: Sys_Quit (after its platform teardown, see ILuiCodHostActions.Shutdown): a non-empty
    // sys_exitCmdLine (02b6a988) is started (Sys_StartProcess 0064c8a0, which always ends in ExitProcess: its
    // ShellExecute thread exits the process, and an unknown name exits directly); else ExitProcess(0) (006f0cfb).
    static void Sys_Quit(ILuiCodHostActions host)
    {
        byte[] exitCmdLine = E.sys_exitCmdLine;
        if (exitCmdLine[0] != 0)
        {
            Sys_StartProcess(host, exitCmdLine);
            return;
        }
        host.ExitProcess(0);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0064c8a0: Sys_StartProcess(exeName): strncmp with "t6sp" / "t6mp" / "t6zm" (4 characters, 006977b0) picks
    // "steam://run/202970" / "steam://run/202990" / "steam://run/212910", which a new thread (CreateThread 00502bd0)
    // opens (GetCurrentDirectoryA, ShellExecuteA "open", then ExitProcess(0) on that thread) while the caller waits
    // (WaitForSingleObject INFINITE). Any other name: ExitProcess(0).
    // ---------------------------------------------------------------------------------------------------------------
    static void Sys_StartProcess(ILuiCodHostActions host, byte[] exeName)
    {
        byte[]? url = null;
        if (StartsWith4(exeName, "t6sp"u8))
            url = "steam://run/202970"u8.ToArray();
        else if (StartsWith4(exeName, "t6mp"u8))
            url = "steam://run/202990"u8.ToArray();
        else if (StartsWith4(exeName, "t6zm"u8))
            url = "steam://run/212910"u8.ToArray();
        if (url == null)
        {
            host.ExitProcess(0);
            return;
        }
        host.ShellExecuteOpen(url);
        host.ExitProcess(0);
    }

    // strncmp(s, prefix, 4) == 0 (006977b0).
    static bool StartsWith4(byte[] s, ReadOnlySpan<byte> prefix)
    {
        for (int i = 0; i < 4; ++i)
        {
            byte c = i < s.Length ? s[i] : (byte)0;
            if (c != prefix[i])
                return false;
            if (c == 0)
                return true;
        }
        return true;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 00544b80: startSingleplayer: 02b6dcb8 = 0; Sys_SetExitCmdLine_desc(Sys_GetExeNameForGame_desc("sp"), 0)
    // (0054ac60, 005c0840).
    // ---------------------------------------------------------------------------------------------------------------
    public static void CL_StartSingleplayer_f(LuiCodCmd cmd)
    {
        E.startProcessFlag_02b6dcb8 = false;
        Sys_SetExitCmdLine_desc(cmd, Sys_GetExeNameForGame_desc("sp"u8));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // t6mp 0054ac60: Sys_GetExeNameForGame_desc(game): (a tolower of game[0] / game[1] whose result is unused);
    // GetModuleFileNameA(NULL, path, 0x104); _splitpath(path, NULL, NULL, fname, ext) (00a7bc35); n = the offset of
    // the last '_' in fname (strrchr 00a77aa0), else strlen(fname); I_strncpyz(02b6de28, fname, min(n - 1, 0x100))
    // (drops the name's last two characters: "t6mp" -> "t6"); I_strncat(02b6de28, 0x100, game); the "_..." suffix
    // when there was one; the extension. Returns 02b6de28.
    // ---------------------------------------------------------------------------------------------------------------
    static byte[] Sys_GetExeNameForGame_desc(ReadOnlySpan<byte> game)
    {
        byte[] path = Host(0x0054ac9c, "Sys_GetExeNameForGame_desc (GetModuleFileNameA)").GetModuleFileName();
        if (path.Length >= 0x104)
            path = path[..0x103];
        SplitPath(path, out byte[] fname, out byte[] ext);
        int underscore = Array.LastIndexOf(fname, (byte)'_');
        int n = underscore >= 0 ? underscore : fname.Length;
        n -= 1;
        if (n > 0x100)
            n = 0x100;
        var result = E.s_exeNameForGame;
        I_strncpyz(result, fname, false, n);
        I_strncat(result, 0x100, game);
        if (underscore >= 0)
            I_strncat(result, 0x100, fname.AsSpan(underscore));
        I_strncat(result, 0x100, ext);
        return result;
    }

    // _splitpath (LIBCMT 00a7bc35) for the fname / ext parts: the last '\\' or '/' ends the directory; the last '.'
    // after it starts the extension (with the dot); fname is what lies between.
    static void SplitPath(byte[] path, out byte[] fname, out byte[] ext)
    {
        int start = 0;
        int drive = path.Length >= 2 && path[1] == ':' ? 2 : 0;
        start = drive;
        for (int i = drive; i < path.Length; ++i)
        {
            if (path[i] == '\\' || path[i] == '/')
                start = i + 1;
        }
        int dot = -1;
        for (int i = path.Length - 1; i >= start; --i)
        {
            if (path[i] == '.')
            {
                dot = i;
                break;
            }
        }
        int end = dot >= 0 ? dot : path.Length;
        fname = path[start..end];
        ext = dot >= 0 ? path[dot..] : [];
    }

    // t6mp 005bbeb0: I_strncat(dest, size, src): appends while the result (with its NUL) fits in size.
    static void I_strncat(byte[] dest, int size, ReadOnlySpan<byte> src)
    {
        int len = Array.IndexOf(dest, (byte)0);
        if (len < 0)
            len = dest.Length;
        foreach (byte b in src)
        {
            if (b == 0 || len + 1 >= size)
                break;
            dest[len++] = b;
        }
        dest[Math.Min(len, dest.Length - 1)] = 0;
    }

    // t6mp 005c0840: Sys_SetExitCmdLine_desc(exeName, 0): I_strncpyz(sys_exitCmdLine 02b6a988, exeName, 0x400);
    // Cbuf_AddText(Com_LocalClients_GetPrimary() (006b40f0), "quit\n") (005bdf70).
    static void Sys_SetExitCmdLine_desc(LuiCodCmd cmd, byte[] exeName)
    {
        int n = Array.IndexOf(exeName, (byte)0);
        I_strncpyz(E.sys_exitCmdLine, exeName.AsSpan(0, n < 0 ? exeName.Length : n), false, 0x400);
        cmd.Cbuf_AddText(E.primaryLocalClient, "quit\n"u8);
    }
}
